package main

import (
	"context"
	"database/sql"
	"errors"
	"fmt"
	"hash/crc32"
	"log"
	"net/netip"
	"sync/atomic"
)

// The Windows detail archive expires independently of the summary DB.
// Reserve space within 2 GB for the WAL, shared memory and a pending write.
const detailedBytes = 2_000_000_000
const parts = 32

type ipArchive struct {
	db       *sql.DB
	maxPages int64
	failed   atomic.Bool
}

func openIPArchive(dir string, budget int64) *ipArchive {
	a := &ipArchive{}
	db, err := sql.Open("sqlite", dir+"/ip-minutes.db")
	if err == nil {
		db.SetMaxOpenConns(1)
		_, err = db.Exec(`PRAGMA journal_mode=WAL;
			PRAGMA synchronous=NORMAL;
			PRAGMA busy_timeout=3000;
			PRAGMA wal_autocheckpoint=1024;
			PRAGMA journal_size_limit=8388608;
			CREATE TABLE IF NOT EXISTS minutes(
				link TEXT NOT NULL, part INTEGER NOT NULL, ts INTEGER NOT NULL,
				signature INTEGER NOT NULL, data BLOB NOT NULL,
				UNIQUE(link,part,ts));
			CREATE INDEX IF NOT EXISTS expiry ON minutes(ts);`)
	}
	if err == nil {
		var pageSize int64
		err = db.QueryRow("PRAGMA page_size").Scan(&pageSize)
		if err == nil {
			a.maxPages = (budget - budget/25) / pageSize
			if a.maxPages < 100 {
				err = errors.New("IP history budget too small")
			} else {
				_, err = db.Exec(fmt.Sprintf("PRAGMA max_page_count=%d", a.maxPages))
			}
		}
	}
	if err != nil {
		if db != nil {
			db.Close()
		}
		log.Printf("IP history disabled: %v", err)
		a.failed.Store(true)
	} else {
		a.db = db
	}
	return a
}

func (a *ipArchive) close() {
	if a.db != nil {
		a.db.Close()
	}
}

// Each address is in one deterministic partition. An exact-IP query reads
// only that partition over the requested time span, even on a busy uplink.
func partOf(ip netip.Addr) int {
	return int(crc32.ChecksumIEEE(ip.AsSlice()) % parts)
}

func (a *ipArchive) prune(cutoff int64) error {
	for {
		var used int64
		err := a.db.QueryRow("SELECT page_count-freelist_count FROM pragma_page_count,pragma_freelist_count").Scan(&used)
		if err != nil {
			return err
		}
		// Bound each transaction even when the machine was offline for weeks.
		limit := cutoff
		// Leave enough pages for another packed minute and its indexes,
		// even in a small archive where a single write exceeds four percent.
		reserve := min(a.maxPages/5, max(2048, a.maxPages/25))
		if used >= a.maxPages-reserve {
			var oldest sql.NullInt64
			if err := a.db.QueryRow("SELECT min(ts) FROM minutes").Scan(&oldest); err != nil {
				return err
			}
			if oldest.Valid {
				limit = max(limit, oldest.Int64+240)
			}
		}
		res, err := a.db.Exec("DELETE FROM minutes WHERE rowid IN (SELECT rowid FROM minutes WHERE ts < ? ORDER BY ts LIMIT ?)", limit, 4*parts)
		if err != nil {
			return err
		}
		n, err := res.RowsAffected()
		if err != nil || n == 0 {
			return err
		}
	}
}

func (a *ipArchive) write(link string, ts int64, b *bucket, summary []byte, days int) {
	if a.db == nil {
		return
	}
	if err := a.saveMinute(link, ts, b, summary, days); err != nil {
		a.failed.Store(true)
		log.Printf("IP detail write failed: %v", err)
	} else {
		a.failed.Store(false)
	}
}

func (a *ipArchive) saveMinute(link string, ts int64, b *bucket, summary []byte, days int) error {
	if err := a.prune(ts - int64(days)*86400); err != nil {
		return err
	}
	// Reuse the v1 packed address codec, including empty partitions. The
	// counters in each header are unused. Link totals live in history.db.
	var groups [parts][]byte
	for i := range groups {
		groups[i] = []byte{1, 0, 0, 0}
	}
	for ip, v := range b.peers {
		p := partOf(ip)
		groups[p] = appendPeer(groups[p], ip, v)
	}
	tx, err := a.db.Begin()
	if err != nil {
		return err
	}
	defer tx.Rollback()
	stmt, err := tx.Prepare("INSERT OR REPLACE INTO minutes(link,part,ts,signature,data) VALUES(?,?,?,?,?)")
	if err != nil {
		return err
	}
	defer stmt.Close()
	// Match each detail set to its summary across shutdown, partial writes
	// or recovery. Never override a newer summary with stale counters.
	signature := crc32.ChecksumIEEE(summary)
	for i, data := range groups {
		if _, err := stmt.Exec(link, i, ts, signature, data); err != nil {
			return err
		}
	}
	return tx.Commit()
}

func (a *ipArchive) previous(link string, ts int64, summary []byte) map[netip.Addr]totals {
	if a == nil || a.db == nil {
		return nil
	}
	rows, err := a.db.Query("SELECT data FROM minutes WHERE link=? AND ts=? AND signature=?", link, ts, crc32.ChecksumIEEE(summary))
	if err != nil {
		return nil
	}
	defer rows.Close()
	out := make(map[netip.Addr]totals)
	count := 0
	for rows.Next() {
		var data []byte
		if rows.Scan(&data) != nil {
			return nil
		}
		if _, _, err := unpack(data, func(ip netip.Addr, v totals) { out[ip] = v }); err != nil {
			return nil
		}
		count++
	}
	if rows.Err() != nil || count != parts {
		return nil
	}
	return out
}

type ipSample struct {
	totals
	found     bool
	signature uint32
}

func (s ipSample) matches(summary []byte) bool {
	return s.signature == crc32.ChecksumIEEE(summary)
}

func (a *ipArchive) lookup(ctx context.Context, link string, selected netip.Addr, start, end int64) (map[int64]ipSample, error) {
	if a.db == nil {
		return nil, errors.New("IP history offline")
	}
	rows, err := a.db.QueryContext(ctx, "SELECT ts,signature,data FROM minutes WHERE link=? AND part=? AND ts>=? AND ts<?", link, partOf(selected), start, end)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	out := make(map[int64]ipSample)
	for rows.Next() {
		var ts int64
		var data []byte
		var s ipSample
		if err := rows.Scan(&ts, &s.signature, &data); err != nil {
			return nil, err
		}
		if _, _, err := unpack(data, func(ip netip.Addr, v totals) {
			if ip == selected {
				s.found = true
				s.totals = v
			}
		}); err != nil {
			return nil, err
		}
		out[ts] = s
	}
	return out, rows.Err()
}
