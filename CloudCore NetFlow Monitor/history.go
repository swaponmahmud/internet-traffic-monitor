package main

import (
	"context"
	"database/sql"
	"encoding/binary"
	"errors"
	"fmt"
	"net/netip"
	"sort"
	"time"

	_ "modernc.org/sqlite"
)

type totals struct{ RX, TX uint64 }

func (v *totals) add(t totals) { v.RX += t.RX; v.TX += t.TX }

type peer struct {
	IP netip.Addr
	totals
	Minutes int
}
type bucket struct {
	totals
	peers   map[netip.Addr]totals
	limited bool
}

func newBucket() *bucket { return &bucket{peers: make(map[netip.Addr]totals)} }
func (b *bucket) record(ip netip.Addr, v totals, pins map[netip.Addr]bool) {
	b.totals.add(v)
	cur, ok := b.peers[ip]
	if !ok && len(b.peers) >= 100000 && !pins[ip] {
		b.limited = true
		return
	}
	cur.add(v)
	b.peers[ip] = cur
}
func rank(rows []peer, sortBy string) {
	sort.Slice(rows, func(i, j int) bool {
		a, b := rows[i], rows[j]
		ax, bx := a.RX, b.RX
		if sortBy == "tx" {
			ax, bx = a.TX, b.TX
		}
		if ax == bx {
			return a.IP.Less(b.IP)
		}
		return ax > bx
	})
}

// Keep the union of the top peers in both directions plus operator pins.
// Full interface counters are independent of this bounded list.
func (b *bucket) compact(n int, pins map[netip.Addr]bool) []byte {
	all := make([]peer, 0, len(b.peers))
	for ip, v := range b.peers {
		all = append(all, peer{ip, v, 1})
	}
	keep := make(map[netip.Addr]bool)
	for _, key := range []string{"rx", "tx"} {
		rank(all, key)
		for _, p := range all[:min(n, len(all))] {
			keep[p.IP] = true
		}
	}
	// Wire format 1. Flags, total byte counters, then address length, IP, RX, TX.
	data := []byte{1, 0}
	data = binary.AppendUvarint(data, b.RX)
	data = binary.AppendUvarint(data, b.TX)
	if b.limited {
		data[1] |= 2
	}
	for _, p := range all {
		if !keep[p.IP] && !pins[p.IP] {
			data[1] |= 1
			continue
		}
		data = appendPeer(data, p.IP, p.totals)
	}
	return data
}

func appendPeer(data []byte, ip netip.Addr, v totals) []byte {
	data = append(data, byte(ip.BitLen()/8))
	data = append(data, ip.AsSlice()...)
	data = binary.AppendUvarint(data, v.RX)
	return binary.AppendUvarint(data, v.TX)
}

var corrupt = errors.New("invalid history data")

func unpack(data []byte, visit func(netip.Addr, totals)) (totals, byte, error) {
	if len(data) < 4 || data[0] != 1 {
		return totals{}, 0, corrupt
	}
	flags := data[1]
	data = data[2:]
	pair := func() (totals, bool) {
		a, i := binary.Uvarint(data)
		if i < 1 {
			return totals{}, false
		}
		b, j := binary.Uvarint(data[i:])
		if j < 1 {
			return totals{}, false
		}
		data = data[i+j:]
		return totals{a, b}, true
	}
	total, ok := pair()
	if !ok {
		return totals{}, 0, corrupt
	}
	for len(data) > 0 {
		l := int(data[0])
		data = data[1:]
		if (l != 4 && l != 16) || l > len(data) {
			return totals{}, 0, corrupt
		}
		ip, _ := netip.AddrFromSlice(data[:l])
		data = data[l:]
		v, ok := pair()
		if !ok {
			return totals{}, 0, corrupt
		}
		visit(ip, v)
	}
	return total, flags, nil
}

type history struct {
	db      *sql.DB
	cfg     config
	details *ipArchive
}

func openHistory(c config) (*history, error) {
	db, err := sql.Open("sqlite", c.Dir+"/history.db")
	if err != nil {
		return nil, err
	}
	db.SetMaxOpenConns(1)
	_, err = db.Exec(fmt.Sprintf("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=4000; PRAGMA wal_autocheckpoint=256; PRAGMA max_page_count=%d; CREATE TABLE IF NOT EXISTS samples (link TEXT, ts INTEGER, data BLOB NOT NULL, PRIMARY KEY(link,ts)) WITHOUT ROWID; CREATE INDEX IF NOT EXISTS by_time ON samples(ts);", c.DiskMiB*256))
	if err != nil {
		db.Close()
		return nil, err
	}
	return &history{db: db, cfg: c}, nil
}
func (h *history) prune(ts int64) error {
	_, err := h.db.Exec("DELETE FROM samples WHERE ts < ?", ts-int64(h.cfg.Days)*86400)
	if err != nil {
		return err
	}
	var used int
	if err = h.db.QueryRow("SELECT (page_count-freelist_count)*page_size/1048576 FROM pragma_page_count,pragma_freelist_count,pragma_page_size").Scan(&used); err != nil {
		return err
	}
	if used*10 >= h.cfg.DiskMiB*9 {
		_, err = h.db.Exec("DELETE FROM samples WHERE ts < (SELECT min(ts)+21600 FROM samples)")
	}
	return err
}
func (h *history) save(ts int64, batches map[string]*bucket) error {
	if err := h.prune(ts); err != nil {
		return err
	}
	for link, b := range batches {
		if len(b.peers) == 0 {
			continue
		}
		var prev []byte
		err := h.db.QueryRow("SELECT data FROM samples WHERE link=? AND ts=?", link, ts).Scan(&prev)
		if err == nil {
			// A restart can split one minute into two writes. Merge the original
			// full set when available, without counting its leaders twice.
			current := b.totals
			previous := h.details.previous(link, ts, prev)
			t, fl, e := unpack(prev, func(ip netip.Addr, v totals) {
				if previous == nil {
					b.record(ip, v, h.cfg.Pins)
				}
			})
			if e != nil {
				return e
			}
			if previous != nil {
				for ip, v := range previous {
					b.record(ip, v, h.cfg.Pins)
				}
				b.limited = b.limited || fl&2 != 0
			} else {
				b.limited = b.limited || fl != 0
			}
			b.totals = current
			b.totals.add(t) // Includes peers that the earlier summary dropped.
		} else if !errors.Is(err, sql.ErrNoRows) {
			return err
		}
		data := b.compact(h.cfg.Limit, h.cfg.Pins)
		if h.details != nil {
			h.details.write(link, ts, b, data, h.cfg.Days)
		}
		if _, err = h.db.Exec("INSERT OR REPLACE INTO samples(link,ts,data) VALUES (?,?,?)", link, ts, data); err != nil {
			return err
		}
	}
	return nil
}

type period struct{ seconds, step int64 }

var periods = map[string]period{"1h": {3600, 60}, "24h": {86400, 300}, "7d": {604800, 3600}, "30d": {2592000, 14400}}

type point struct {
	Time int64
	totals
	Minutes int
}
type report struct {
	Link, IP  string
	End, Step int64
	Series    []point
	Top       []peer
	totals
	Minutes, Trimmed, Overflow                int
	LinkMinutes, DetailedMinutes, IdleMinutes int
	DetailedFrom                              int64
	DetailError                               bool
	PartialRank                               bool
	Latest                                    int64
	LatestTop                                 []peer
	Alerts                                    []peer
}

func (h *history) query(ctx context.Context, link, sortBy string, p period, selected netip.Addr, now time.Time) (report, error) {
	end := now.Unix() / 60 * 60
	start := end - p.seconds
	r := report{Link: link, End: end, Step: p.step, Series: make([]point, p.seconds/p.step), Top: []peer{}, LatestTop: []peer{}, Alerts: []peer{}}
	if selected.IsValid() {
		r.IP = selected.String()
	}
	for i := range r.Series {
		r.Series[i].Time = start + int64(i)*p.step
	}
	var detail map[int64]ipSample
	if selected.IsValid() && h.details != nil {
		var err error
		detail, err = h.details.lookup(ctx, link, selected, start, end)
		if err != nil {
			if ctx.Err() != nil {
				return r, ctx.Err()
			}
			r.DetailError = true
		}
	}
	rows, err := h.db.QueryContext(ctx, "SELECT ts,data FROM samples WHERE link=? AND ts>=? AND ts<? ORDER BY ts DESC", link, start, end)
	if err != nil {
		return r, err
	}
	defer rows.Close()
	merged := make(map[netip.Addr]peer)
	var ts int64
	var data []byte
	for rows.Next() {
		if err = rows.Scan(&ts, &data); err != nil {
			return r, err
		}
		pt := &r.Series[(ts-start)/p.step]
		r.LinkMinutes++
		first := r.Latest == 0
		if first {
			r.Latest = ts
		}
		var value totals
		seen := false
		t, flags, e := unpack(data, func(ip netip.Addr, v totals) {
			if first {
				r.LatestTop = append(r.LatestTop, peer{ip, v, 1})
				if h.cfg.Alert > 0 && max(v.RX, v.TX) >= uint64(h.cfg.Alert)*7500000 {
					r.Alerts = append(r.Alerts, peer{ip, v, 1})
				}
			}
			if ip == selected {
				value, seen = v, true
			}
			row, exists := merged[ip]
			if !exists && len(merged) >= 250000 {
				r.PartialRank = true
				return
			}
			row.IP = ip
			row.totals.add(v)
			row.Minutes++
			merged[ip] = row
		})
		if e != nil {
			return r, e
		}
		if flags&1 != 0 {
			r.Trimmed++
		}
		if flags&2 != 0 {
			r.Overflow++
		}
		if !selected.IsValid() {
			pt.totals.add(t)
			pt.Minutes++
			r.totals.add(t)
			r.Minutes++
		} else {
			if d, ok := detail[ts]; ok && d.matches(data) {
				if d.found {
					value, seen = d.totals, true
				}
				if flags&2 == 0 {
					r.DetailedMinutes++
					r.DetailedFrom = ts // Rows arrive newest first.
					if !seen {
						r.IdleMinutes++
						seen = true // Complete minute, no IPFIX record for this address.
					}
				}
			}
			if seen {
				pt.totals.add(value)
				pt.Minutes++
				r.totals.add(value)
				r.Minutes++
			}
		}
	}
	if selected.IsValid() && r.Minutes == r.IdleMinutes {
		// An unknown IP should not show a fabricated flat graph.
		r.Minutes, r.IdleMinutes = 0, 0
		for i := range r.Series {
			r.Series[i].Minutes = 0
		}
	}
	if err = rows.Err(); err != nil {
		return r, err
	}
	for _, v := range merged {
		r.Top = append(r.Top, v)
	}
	rank(r.Top, sortBy)
	r.Top = r.Top[:min(len(r.Top), 100)]
	rank(r.LatestTop, sortBy)
	r.LatestTop = r.LatestTop[:min(len(r.LatestTop), 100)]
	return r, nil
}
