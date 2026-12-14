//go:build desktop && windows

package main

import (
	"context"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"net/netip"
	"strings"
	"testing"
	"time"
)

func TestWindowsLocalAccess(t *testing.T) {
	c := testConfig(t)
	h, err := openHistory(c)
	if err != nil {
		t.Fatal(err)
	}
	defer h.db.Close()
	d := &desktop{dir: t.TempDir(), store: h, host: "127.0.0.1:30000", key: newToken(), session: newToken(), quit: make(chan struct{}, 1)}
	d.configureLocked(connection{Port: 2055})
	defer d.shutdown()
	request := func(path, method, body, origin string, auth bool, want int) *httptest.ResponseRecorder {
		t.Helper()
		req := httptest.NewRequest(method, "http://"+d.host+path, strings.NewReader(body))
		if auth {
			req.AddCookie(&http.Cookie{Name: "cc_flow_session", Value: d.session})
		}
		if method == "POST" {
			req.Header.Set("X-CloudCore-Action", "desktop")
		}
		req.Header.Set("Origin", origin)
		w := httptest.NewRecorder()
		d.ServeHTTP(w, req)
		if w.Code != want {
			t.Fatalf("%s %d, expected %d", path, w.Code, want)
		}
		return w
	}
	request("/", "GET", "", "", false, 401)
	request("/login", "POST", "bad", "", false, 403)
	request("/login", "POST", d.key, "https://invalid.example", false, 403)
	r := request("/login", "POST", d.key, "http://"+d.host, false, 204)
	ck := r.Result().Cookies()[0]
	if !ck.HttpOnly || ck.SameSite != http.SameSiteStrictMode || ck.Value != d.session {
		t.Fatal("session cookie")
	}
	r = request("/", "GET", "", "", true, 200)
	for _, s := range []string{"Publisher: CloudCoreSoft", "Windows x64", "https://cloudcoresoft.com/", ">About</button>", "setupDialog", "/desktop.js"} {
		if !strings.Contains(r.Body.String(), s) {
			t.Fatal("missing", s)
		}
	}
	request("/desktop/connection", "POST", "{}", "", true, 400)
	request("/desktop/quit", "GET", "", "", true, 405)
	request("/desktop/quit", "POST", "", "http://example.com", true, 403)
	request("/desktop/quit", "POST", "", "", true, 204)
}
func TestDesktopReceiver(t *testing.T) {
	f := connection{"192.0.2.22", "192.0.2.21", "WAN-1", 4, 2055}
	if e := f.check(); e != nil {
		t.Fatal(e)
	}
	for _, ip := range []string{"", "0.0.0.0", "127.0.0.1", "::1", f.Router} {
		b := f
		b.Local = ip
		if b.check() == nil {
			t.Fatalf("unusable address %s", ip)
		}
	}
	c := testConfig(t)
	c.Exporter = netip.MustParseAddr("127.0.0.1")
	h, err := openHistory(c)
	if err != nil {
		t.Fatal(err)
	}
	defer h.db.Close()
	sock, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		t.Fatal(err)
	}
	defer sock.Close()
	s := &stats{}
	done := make(chan error, 1)
	go func() { done <- collect(sock, h, s) }()
	out, err := net.DialUDP("udp4", nil, sock.LocalAddr().(*net.UDPAddr))
	if err != nil {
		t.Fatal(err)
	}
	defer out.Close()
	data := append(wire(flow{remote, local, 4, 21, 750000000}), wire(flow{local, other, 21, 4, 375000000})...)
	data = append(data, wire(flow{local, other, 21, 201, 10000})...)
	for _, v := range [][]byte{template(false), message(258, data)} {
		if n, err := out.Write(v); err != nil || n != len(v) {
			t.Fatal(io.ErrShortWrite)
		}
	}
	deadline := time.Now().Add(4 * time.Second)
	for s.Records.Load() != 3 && time.Now().Before(deadline) {
		time.Sleep(10 * time.Millisecond)
	}
	sock.Close()
	<-done
	r, err := h.query(context.Background(), "INT", "rx", periods["1h"], netip.Addr{}, time.Now().Add(time.Minute))
	if err != nil || r.RX != 750000000 || r.TX != 375000000 || s.Unmatched.Load() != 1 || len(r.Top) != 2 || r.Top[0].IP != remote || r.Top[1].IP != other {
		t.Fatal("UDP totals", err, r.RX, r.TX)
	}
}
