package main

import (
	"context"
	"net/netip"
	"testing"
	"time"
)

func withDetails(t *testing.T, c config, budget int64) *history {
	t.Helper()
	h, err := openHistory(c)
	if err != nil {
		t.Fatal(err)
	}
	h.details = openIPArchive(c.Dir, budget)
	if h.details.failed.Load() {
		t.Fatal("IP archive unavailable")
	}
	t.Cleanup(func() { h.details.close(); h.db.Close() })
	return h
}

func TestIPContinuity(t *testing.T) {
	c := testConfig(t)
	c.Limit = 1
	now := time.Unix(1800000000, 0)
	low := netip.MustParseAddr("2001:db8::aa")
	// First save a legacy minute with no detailed history.
	h, err := openHistory(c)
	if err != nil {
		t.Fatal(err)
	}
	write := func(offset int, rx uint64, limited bool) {
		t.Helper()
		b := newBucket()
		b.record(remote, totals{9000, 8000}, nil)
		if rx > 0 {
			b.record(low, totals{rx, 1}, nil)
		}
		b.limited = limited
		if err := h.save(now.Unix()-int64(offset)*60, map[string]*bucket{"INT": b}); err != nil {
			t.Fatal(err)
		}
		if h.details != nil && h.details.failed.Load() {
			t.Fatal("detail write failed")
		}
	}
	write(7, 1, false)
	h.db.Close()
	h = withDetails(t, c, detailedBytes)
	write(6, 2, false)      // below the ranking cutoff
	write(5, 20_000, false) // top
	write(4, 3, false)      // below the ranking cutoff again
	write(3, 0, false)      // known idle
	write(2, 0, true)       // incomplete, cannot infer idle
	// No data in minute 1 or before minute 7.
	h.details.close()
	h.db.Close()
	h = withDetails(t, c, detailedBytes)
	query := func(ip netip.Addr, period string) report {
		t.Helper()
		r, e := h.query(context.Background(), "INT", "rx", periods[period], ip, now)
		if e != nil || r.DetailError {
			t.Fatal(e, r.DetailError)
		}
		return r
	}
	for key := range periods {
		r := query(low, key)
		if r.RX != 20005 || r.TX != 3 || r.Minutes != 4 || r.LinkMinutes != 6 || r.DetailedMinutes != 4 || r.DetailedFrom != now.Unix()-360 || r.IdleMinutes != 1 {
			t.Fatalf("wrong IP history for %s: %d/%d, %d minutes, %d idle", key, r.RX, r.TX, r.Minutes, r.IdleMinutes)
		}
		if r.Top[0].IP != remote || len(r.LatestTop) != 1 {
			t.Fatal("rankings changed")
		}
	}
	r := query(low, "1h")
	for i, want := range []int{0, 1, 1, 1, 1, 0, 0} {
		if r.Series[len(r.Series)-7+i].Minutes != want {
			t.Fatalf("bad data/gap at %d", i)
		}
	}
	if r := query(netip.MustParseAddr("192.0.2.218"), "1h"); r.Minutes != 0 {
		t.Fatal("invented unknown IP")
	}
	if r := query(netip.Addr{}, "1h"); r.Minutes != 6 || r.RX != 74006 || r.TX != 48004 {
		t.Fatal("wrong totals", r.Minutes, r.RX, r.TX)
	}
	// Same-minute restart: preserve non-leaders and avoid double-counting leaders.
	write(4, 4, false)
	if r := query(low, "1h"); r.RX != 20009 || r.TX != 4 || r.Minutes != 4 {
		t.Fatal("restart lost IP data", r.RX, r.TX, r.Minutes)
	}
	if r := query(netip.Addr{}, "1h"); r.RX != 83010 || r.TX != 56005 {
		t.Fatal("restart double-counted bytes", r.RX, r.TX)
	}
	if err := h.details.prune(now.Unix()); err != nil {
		t.Fatal(err)
	}
	if r := query(low, "1h"); r.Minutes != 1 || r.RX != 20000 {
		t.Fatal("expired detail did not fall back to summary")
	}
	if r := query(remote, "1h"); r.Minutes != 6 {
		t.Fatal("summary pruned with details")
	}
}

func TestIPBudgetAndFailure(t *testing.T) {
	c := testConfig(t)
	c.Limit = 1
	h := withDetails(t, c, 1024*1024)
	ts := int64(1800000000)
	for i := 0; i < 48; i++ {
		b := newBucket()
		for j := 0; j < 4000; j++ {
			b.record(netip.AddrFrom4([4]byte{10, 1, byte(j >> 8), byte(j)}), totals{uint64(j) + 1, 12345}, nil)
		}
		if err := h.save(ts+int64(i*60), map[string]*bucket{"INT": b}); err != nil || h.details.failed.Load() {
			t.Fatal("archive full", i, err)
		}
	}
	var oldest, newest, pages int64
	if err := h.details.db.QueryRow("SELECT min(ts),max(ts) FROM minutes").Scan(&oldest, &newest); err != nil || oldest <= ts || newest != ts+47*60 {
		t.Fatal(oldest, newest, err)
	}
	if err := h.details.db.QueryRow("PRAGMA page_count").Scan(&pages); err != nil || pages > h.details.maxPages {
		t.Fatal(pages, err)
	}
	h.details.close()
	b := newBucket()
	b.record(remote, totals{12, 34}, nil)
	if err := h.save(ts+48*60, map[string]*bucket{"INT": b}); err != nil || !h.details.failed.Load() {
		t.Fatal("missing warning", err)
	}
	r, e := h.query(context.Background(), "INT", "tx", periods["1h"], remote, time.Unix(ts+49*60, 0))
	if e != nil || !r.DetailError || r.TX != 34 || r.LinkMinutes != 49 {
		t.Fatal("summary affected", e, r.TX, r.LinkMinutes)
	}
}
