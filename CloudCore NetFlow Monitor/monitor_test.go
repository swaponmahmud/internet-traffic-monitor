package main

import (
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/json"
	"fmt"
	"net/http"
	"net/http/httptest"
	"net/netip"
	"strings"
	"testing"
	"time"
)

var local = netip.MustParseAddr("10.1.1.5")
var remote = netip.MustParseAddr("203.0.113.8")
var other = netip.MustParseAddr("198.51.100.6")

func message(id uint16, payload []byte) []byte {
	raw := make([]byte, 20)
	be.PutUint16(raw, 10)
	be.PutUint16(raw[2:], uint16(len(payload)+20))
	be.PutUint16(raw[16:], id)
	be.PutUint16(raw[18:], uint16(len(payload)+4))
	return append(raw, payload...)
}
func template(v6 bool) []byte {
	src, dst, w := 8, 12, 4
	if v6 {
		src, dst, w = 27, 28, 16
	}
	var b []byte
	for _, v := range []int{258, 5, src, w, dst, w, 10, 4, 14, 4, 1, 8} {
		b = be.AppendUint16(b, uint16(v))
	}
	return message(2, b)
}
func wire(f flow) []byte {
	b := append(f.src.AsSlice(), f.dst.AsSlice()...)
	b = be.AppendUint32(b, f.in)
	b = be.AppendUint32(b, f.out)
	return be.AppendUint64(b, f.bytes)
}
func TestIPFIX(t *testing.T) {
	var d decoder
	now := time.Now()
	var flows []flow
	ingest := func(p []byte, port uint16) {
		t.Helper()
		if err := d.decode(p, port, now, func(f flow) { flows = append(flows, f) }); err != nil {
			t.Fatal(err)
		}
	}
	in := flow{remote, local, 4, 1, 9000000000}
	out := flow{local, remote, 1, 4, 510}
	frame := message(258, append(wire(in), wire(out)...))
	ingest(template(false), 12)
	ingest(frame, 13)
	be.PutUint32(frame[12:], 22)
	ingest(frame, 12)
	if d.unknown != 2 || len(flows) > 0 {
		t.Fatal("session or domain isolation")
	}
	be.PutUint32(frame[12:], 0)
	ingest(frame, 12)
	if len(flows) != 2 || flows[0] != in || flows[1] != out {
		t.Fatal(flows)
	}
	v6 := flow{netip.MustParseAddr("2001:db8::2"), netip.MustParseAddr("2001:db8::7"), 1, 4, 1024}
	ingest(template(true), 12)
	ingest(message(258, wire(v6)), 12)
	if len(flows) != 3 || flows[2] != v6 {
		t.Fatal("ipv6")
	}
	now = now.Add(2 * time.Hour)
	ingest(frame, 12)
	if d.unknown != 3 {
		t.Fatal("expired")
	}
	for _, pkt := range [][]byte{frame[:19], {1}, message(2, []byte{1, 2, 0, 1}), message(2, []byte{1, 2, 0, 1, 0, 1, 0, 0})} {
		if d.decode(pkt, 12, now, func(flow) {}) == nil {
			t.Fatal("bad frame accepted")
		}
	}
}
func TestRanksAndPins(t *testing.T) {
	b := newBucket()
	pins := map[netip.Addr]bool{local: true}
	b.record(remote, totals{1200, 5}, pins)
	b.record(other, totals{10, 2000}, pins)
	b.record(local, totals{1, 2}, pins)
	b.record(netip.MustParseAddr("192.0.2.10"), totals{800, 100}, pins)
	raw := b.compact(1, pins)
	var ips []netip.Addr
	total, fl, e := unpack(raw, func(ip netip.Addr, v totals) { ips = append(ips, ip) })
	if fl != 1 || e != nil || total != b.totals || len(ips) != 3 || ips[2] != local {
		t.Fatal(fl, e, total, ips)
	}
	if _, _, e := unpack(raw[:len(raw)-1], func(netip.Addr, totals) {}); e == nil {
		t.Fatal("truncated data accepted")
	}
}
func testConfig(t *testing.T) config {
	t.Helper()
	t.Setenv("FLOW_INTERFACES", "INT=4,BDIX=5")
	t.Setenv("FLOW_HOST", "172.30.0.2")
	t.Setenv("FLOW_EXPORTER", "172.30.0.1")
	t.Setenv("FLOW_ADMIN_CIDR", "10.0.0.0/8")
	t.Setenv("FLOW_AUTH_HASH", fmt.Sprintf("%x", sha256.Sum256([]byte("only-for-unit-tests"))))
	t.Setenv("FLOW_DATA", t.TempDir())
	t.Setenv("FLOW_ALERT_MBPS", "150")
	c, e := configuration()
	if e != nil {
		t.Fatal(e)
	}
	return c
}
func TestStore(t *testing.T) {
	c := testConfig(t)
	h, e := openHistory(c)
	if e != nil {
		t.Fatal(e)
	}
	now := time.Unix(1800000000, 0)
	b := batch{now.Unix() - 60, map[string]*bucket{}}
	for _, f := range []flow{{remote, local, 4, 1, 9000000000}, {remote, other, 4, 1, 2250000000}, {local, other, 1, 4, 750000000}, {local, remote, 1, 5, 99}} {
		if !b.ingest(f, c) {
			t.Fatal(f)
		}
	}
	if b.ingest(flow{local, remote, 1, 7, 100}, c) {
		t.Fatal("wrong VLAN")
	}
	if e = h.save(b.ts, b.buckets); e != nil {
		t.Fatal(e)
	}
	h.db.Close()
	h, e = openHistory(c)
	if e != nil {
		t.Fatal(e)
	}
	defer h.db.Close()
	for _, p := range periods {
		r, err := h.query(context.Background(), "INT", "rx", p, netip.Addr{}, now)
		if err != nil || len(r.Top) != 2 || r.Top[0].IP != remote || r.RX != 11250000000 || r.TX != 750000000 || len(r.Alerts) != 1 || r.Minutes != 1 || r.Series[0].Minutes != 0 {
			t.Fatal(err, r.RX, r.TX, r.Minutes, r.Top)
		}
		r, err = h.query(context.Background(), "INT", "tx", p, remote, now)
		if err != nil || r.TX != 0 || r.Top[0].IP != other || r.Minutes != 1 || r.RX != 11250000000 {
			t.Fatal(r.Top)
		}
	}
	if e = h.prune(now.Unix() + 31*86400); e != nil {
		t.Fatal(e)
	}
	var n int
	if e = h.db.QueryRow("SELECT count(*) FROM samples").Scan(&n); e != nil || n != 0 {
		t.Fatal(e, n)
	}
}
func TestMinuteLeaders(t *testing.T) {
	c := testConfig(t)
	h, err := openHistory(c)
	if err != nil {
		t.Fatal(err)
	}
	defer h.db.Close()
	now := time.Unix(1800000000, 0)
	for i, rx := range []uint64{3000000000, 100} {
		b := newBucket()
		b.record(remote, totals{rx, 110}, nil)
		b.record(other, totals{7500000, 10}, nil)
		if err = h.save(now.Unix()-120+int64(i*60), map[string]*bucket{"INT": b}); err != nil {
			t.Fatal(err)
		}
	}
	for _, order := range []string{"rx", "tx"} {
		r, err := h.query(context.Background(), "INT", order, periods["1h"], remote, now)
		want := other
		if order == "tx" {
			want = remote
		}
		if err != nil || r.Latest != now.Unix()-60 || len(r.LatestTop) != 2 || r.LatestTop[0].IP != want || r.LatestTop[0].Minutes != 1 || len(r.Top) != 2 || r.Top[0].IP != remote {
			t.Fatal(err, r.LatestTop, r.Top)
		}
	}
}
func TestWeb(t *testing.T) {
	c := testConfig(t)
	h, e := openHistory(c)
	if e != nil {
		t.Fatal(e)
	}
	defer h.db.Close()
	if _, e = serverCertificate(c); e != nil {
		t.Fatal(e)
	}
	handler := handler(h, &stats{})
	for _, tc := range []struct {
		path, ip, pw string
		want         int
	}{
		{"/", "10.0.1.1", "", 401}, {"/", "192.0.2.1", "only-for-unit-tests", 403}, {"/", "10.0.1.1", "only-for-unit-tests", 200},
		{"/curve.js", "10.0.1.1", "only-for-unit-tests", 200},
		{"/api/report?range=wrong", "10.0.1.1", "only-for-unit-tests", 400},
		{"/api/report?range=1h&order=rx&link=INT", "10.0.1.1", "only-for-unit-tests", 200},
	} {
		req := httptest.NewRequest("GET", tc.path, nil)
		req.RemoteAddr = tc.ip + ":1234"
		req.SetBasicAuth("monitor", tc.pw)
		w := httptest.NewRecorder()
		handler.ServeHTTP(w, req)
		if w.Code != tc.want {
			t.Errorf("status %d want %d", w.Code, tc.want)
		}
		if tc.want == http.StatusOK && tc.path == "/" {
			for _, label := range []string{"Publisher: CloudCoreSoft", "https://cloudcoresoft.com/", ">About</button>"} {
				if !strings.Contains(w.Body.String(), label) {
					t.Fatal(label)
				}
			}
			if strings.Index(w.Body.String(), "/curve.js") < 0 || strings.Index(w.Body.String(), "/curve.js") >= strings.Index(w.Body.String(), "/app.js") {
				t.Fatal("chart scripts missing or in the wrong order")
			}
			page := w.Body.String()
			if strings.Contains(page, "Data transferred") || strings.Contains(page, `class="metrics"`) {
				t.Fatal("unexpected transfer summary on the chart")
			}
			for _, label := range []string{`id="plot"`, `class="legend"`, ">Download</span>", ">Upload</span>"} {
				if !strings.Contains(page, label) {
					t.Fatal("missing chart element", label)
				}
			}
		} else if tc.path == "/curve.js" {
			if !strings.Contains(w.Body.String(), "function trafficCurve(") || !strings.Contains(w.Header().Get("Content-Type"), "javascript") {
				t.Fatal("missing chart renderer")
			}
		} else if tc.want == 200 && !json.Valid(w.Body.Bytes()) {
			t.Fatal(w.Body.String())
		}
	}
}
func TestBatchThroughput(t *testing.T) {
	// 60 one-second groups of records with exactly 1.5 Gbit/s of reported traffic.
	c := testConfig(t)
	b := batch{0, map[string]*bucket{}}
	var d decoder
	now := time.Now()
	send := func(p []byte) {
		if err := d.decode(p, 1, now, func(f flow) { b.ingest(f, c) }); err != nil {
			t.Fatal(err)
		}
	}
	send(template(false))
	p := message(258, bytes.Repeat(wire(flow{remote, local, 4, 1, 3750}), 50))
	for range 60000 {
		send(p)
	}
	if b.buckets["INT"].RX != 11250000000 {
		t.Fatal("unexpected total")
	}
	t.Log("3 million synthetic IPFIX records processed in", time.Since(now))
}
func FuzzIPFIX(f *testing.F) {
	f.Add(template(false))
	f.Add(message(258, wire(flow{local, remote, 1, 2, 300})))
	f.Fuzz(func(t *testing.T, b []byte) {
		var d decoder
		now := time.Now()
		d.decode(template(false), 1, now, func(flow) {})
		d.decode(b, 1, now, func(flow) {})
	})
}
