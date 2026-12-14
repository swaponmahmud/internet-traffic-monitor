//go:build desktop && windows

package main

import (
	"context"
	"crypto/rand"
	"crypto/subtle"
	_ "embed"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"golang.org/x/sys/windows"
	"io"
	"log"
	"net"
	"net/http"
	"net/netip"
	"os"
	"path/filepath"
	"regexp"
	"runtime"
	"runtime/debug"
	"strconv"
	"strings"
	"sync"
	"time"
)

//go:embed windows/controls.html
var controls string

//go:embed windows/desktop.css
var desktopCSS []byte

//go:embed windows/desktop.js
var desktopJS []byte

const appTitle = "CloudCore NetFlow Monitor"

type connection struct {
	Local     string `json:"local"`
	Router    string `json:"router"`
	Interface string `json:"interface"`
	Index     uint32 `json:"index"`
	Port      int    `json:"port"`
}
type networkChoice struct {
	Name string
	IP   string
}

func addresses() []networkChoice {
	choices := []networkChoice{}
	cards, _ := net.Interfaces()
	for _, card := range cards {
		if card.Flags&net.FlagUp == 0 {
			continue
		}
		addrs, _ := card.Addrs()
		for _, entry := range addrs {
			p, err := netip.ParsePrefix(entry.String())
			if err == nil && p.Addr().Is4() && p.Addr().IsGlobalUnicast() {
				choices = append(choices, networkChoice{card.Name, p.Addr().String()})
			}
		}
	}
	return choices
}
func localAddress(s string) bool {
	for _, a := range addresses() {
		if a.IP == s {
			return true
		}
	}
	return false
}
func (p connection) check() error {
	if !regexp.MustCompile("^[a-zA-Z0-9_. -]{1,40}$").MatchString(p.Interface) || strings.TrimSpace(p.Interface) != p.Interface || p.Index == 0 {
		return errors.New("Enter the exact uplink name and a positive ifIndex (the last number of the name OID).")
	}
	for _, ip := range []string{p.Router, p.Local} {
		a, err := netip.ParseAddr(ip)
		if err != nil || !a.Is4() || !a.IsGlobalUnicast() {
			return errors.New("Choose one PC IPv4 address and one router IPv4 address.")
		}
	}
	if p.Local == p.Router || p.Port < 1024 || p.Port > 65535 {
		return errors.New("Use distinct IPv4 addresses and a UDP port from 1024 through 65535.")
	}
	return nil
}

func saveJSON(path string, v any) error {
	data, err := json.MarshalIndent(v, "", "  ")
	if err != nil {
		return err
	}
	f, err := os.CreateTemp(filepath.Dir(path), ".cc-*")
	if err != nil {
		return err
	}
	defer os.Remove(f.Name())
	_, err = f.Write(data)
	closeErr := f.Close()
	if err != nil {
		return err
	}
	if closeErr != nil {
		return closeErr
	}
	return os.Rename(f.Name(), path)
}

type listener struct {
	socket *net.UDPConn
	done   chan error
}
type desktop struct {
	mu                 sync.Mutex
	dir                string
	store              *history
	active             connection
	listening          *listener
	counters           *stats
	view               http.Handler
	problem            string
	quit               chan struct{}
	host, key, session string
	closing            bool
}

func (d *desktop) stopLocked() {
	if a := d.listening; a != nil {
		a.socket.Close()
		<-a.done // the last partial minute has been saved
		d.listening = nil
	}
}
func (d *desktop) shutdown() {
	d.mu.Lock()
	defer d.mu.Unlock()
	d.closing = true
	d.stopLocked()
}
func (d *desktop) configureLocked(p connection) {
	d.stopLocked()
	d.active = p
	d.problem = ""
	c := d.store.cfg
	label := p.Interface
	if p.Index == 0 {
		label = "Uplink"
	}
	c.Names = []string{label}
	c.Links = map[uint32]string{p.Index: label}
	c.Exporter, _ = netip.ParseAddr(p.Router)
	c.UDP = net.JoinHostPort(p.Local, strconv.Itoa(p.Port))
	d.store = &history{db: d.store.db, cfg: c, details: d.store.details}
	d.counters = &stats{}
	d.view = dashboard(d.store, d.counters, "Windows x64", controls)
	d.tryListenLocked()
}
func (d *desktop) tryListenLocked() {
	p := d.active
	if d.closing || p.Index == 0 {
		return
	}
	if a := d.listening; a != nil {
		select {
		case err := <-a.done:
			a.socket.Close()
			d.listening = nil
			log.Printf("receiver stopped: %v", err)
		default:
			if localAddress(p.Local) {
				return
			}
			d.stopLocked()
		}
	}
	if !localAddress(p.Local) {
		d.problem = "The selected PC address is offline. Reconnect the adapter or select a different PC IP. Retrying automatically."
		return
	}
	sock, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.ParseIP(p.Local), Port: p.Port})
	if err != nil {
		d.problem = fmt.Sprintf("UDP %d is unavailable. Close the old collector or check the port. Retrying automatically.", p.Port)
		if errors.Is(err, windows.WSAEADDRINUSE) {
			d.problem = fmt.Sprintf("UDP %d is already in use. Close the old collector. Retrying automatically.", p.Port)
		}
		return
	}
	d.problem = ""
	_ = sock.SetReadBuffer(8 << 20)
	a := &listener{sock, make(chan error, 1)}
	d.listening = a
	store, counts := d.store, d.counters
	go func() { a.done <- collect(sock, store, counts) }()
}
func (d *desktop) connectionAPI(w http.ResponseWriter, r *http.Request) {
	d.mu.Lock()
	defer d.mu.Unlock()
	if d.closing {
		http.Error(w, "Monitor is stopping", 503)
		return
	}
	if r.Method == http.MethodPost {
		var p connection
		dec := json.NewDecoder(http.MaxBytesReader(w, r.Body, 2048))
		dec.DisallowUnknownFields()
		if dec.Decode(&p) != nil || dec.Decode(new(any)) != io.EOF {
			http.Error(w, "Check all connection values.", 400)
			return
		}
		if err := p.check(); err != nil {
			http.Error(w, err.Error(), 400)
			return
		}
		if !localAddress(p.Local) {
			http.Error(w, "Select an active IPv4 address on this PC.", 400)
			return
		}
		if err := saveJSON(filepath.Join(d.dir, "windows.json"), p); err != nil {
			http.Error(w, "Cannot save the local profile. Check disk space and permissions.", 500)
			return
		}
		if d.active != p {
			d.configureLocked(p)
		}
	}
	send(w, map[string]any{"profile": d.active, "addresses": addresses(), "listening": d.listening != nil, "problem": d.problem, "packets": d.counters.Packets.Load(), "matches": d.counters.LastMatch.Load(), "rejected": d.counters.Rejected.Load()})
}
func secureMatch(got, want string) bool {
	return want != "" && subtle.ConstantTimeCompare([]byte(got), []byte(want)) == 1
}
func (d *desktop) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	responseHeaders(w)
	if r.Host != d.host || (r.Header.Get("Origin") != "" && r.Header.Get("Origin") != "http://"+d.host) {
		http.Error(w, "Use the local shortcut", 403)
		return
	}
	if r.Method != http.MethodGet && (r.Method != http.MethodPost || r.Header.Get("X-CloudCore-Action") != "desktop") {
		http.Error(w, "Unsupported request", 405)
		return
	}
	const cookie = "cc_flow_session"
	switch r.URL.Path {
	case "/start":
		w.Header().Set("Content-Type", "text/html; charset=utf-8")
		io.WriteString(w, "<!doctype html><html lang=en><meta charset=utf-8><title>"+appTitle+"</title><p>Opening CloudCore NetFlow Monitor…</p><script src='/open.js'></script></html>")
		return
	case "/open.js":
		w.Header().Set("Content-Type", "text/javascript")
		io.WriteString(w, `const key=location.hash.slice(1);history.replaceState(null,"","/start");fetch("/login",{method:"POST",headers:{"X-CloudCore-Action":"desktop"},body:key}).then(r=>{if(!r.ok)throw Error();location.replace("/")}).catch(()=>document.querySelector("p").textContent="Open CloudCore NetFlow Monitor again from the desktop.")`)
		return
	case "/login":
		b, err := io.ReadAll(http.MaxBytesReader(w, r.Body, 100))
		if r.Method != http.MethodPost || err != nil || !secureMatch(string(b), d.key) {
			http.Error(w, "Launch from the desktop", 403)
			return
		}
		http.SetCookie(w, &http.Cookie{Name: cookie, Value: d.session, Path: "/", HttpOnly: true, SameSite: http.SameSiteStrictMode})
		w.WriteHeader(204)
		return
	}
	ck, err := r.Cookie(cookie)
	if err != nil || !secureMatch(ck.Value, d.session) {
		http.Error(w, "Open CloudCore NetFlow Monitor from your desktop to start a session.", 401)
		return
	}
	switch r.URL.Path {
	case "/desktop/connection":
		d.connectionAPI(w, r)
	case "/desktop/quit":
		if r.Method != http.MethodPost {
			http.Error(w, "Use the Quit button", 405)
			return
		}
		w.WriteHeader(204)
		select {
		case d.quit <- struct{}{}:
		default:
		}
	case "/desktop.js":
		w.Header().Set("Content-Type", "text/javascript; charset=utf-8")
		w.Write(desktopJS)
	case "/desktop.css":
		w.Header().Set("Content-Type", "text/css")
		w.Write(desktopCSS)
	default:
		d.mu.Lock()
		view := d.view
		d.mu.Unlock()
		view.ServeHTTP(w, r)
	}
}

type running struct {
	Port int
	Key  string
}

func (r running) URL() string { return fmt.Sprintf("http://127.0.0.1:%d/start#%s", r.Port, r.Key) }
func (r running) show() error {
	if len(os.Args) == 2 && os.Args[1] == "--no-browser" {
		return nil
	}
	return windows.ShellExecute(0, windows.StringToUTF16Ptr("open"), windows.StringToUTF16Ptr(r.URL()), nil, nil, windows.SW_SHOWNORMAL)
}
func newToken() string { var b [32]byte; rand.Read(b[:]); return hex.EncodeToString(b[:]) }

func desktopMain() error {
	base := os.Getenv("LOCALAPPDATA")
	if !filepath.IsAbs(base) {
		return errors.New("Windows Local AppData is unavailable.")
	}
	dir := filepath.Join(base, "CloudCoreSoft", "NetFlowMonitor")
	if err := os.MkdirAll(dir, 0700); err != nil {
		return err
	}
	state := filepath.Join(dir, "running.json")
	lock, err := os.OpenFile(filepath.Join(dir, "monitor.lock"), os.O_RDWR|os.O_CREATE, 0600)
	if err != nil {
		return err
	}
	defer lock.Close()
	if err = windows.LockFileEx(windows.Handle(lock.Fd()), windows.LOCKFILE_EXCLUSIVE_LOCK|windows.LOCKFILE_FAIL_IMMEDIATELY, 0, 1, 0, &windows.Overlapped{}); err != nil {
		if !errors.Is(err, windows.ERROR_LOCK_VIOLATION) {
			return err
		}
		for range 40 {
			b, _ := os.ReadFile(state)
			var r running
			if json.Unmarshal(b, &r) == nil && r.Port > 0 && r.Port < 65536 && regexp.MustCompile("^[a-f0-9]{64}$").MatchString(r.Key) {
				return r.show()
			}
			time.Sleep(100 * time.Millisecond)
		}
		return errors.New("The monitor is starting. Please reopen it in a few seconds.")
	}
	os.Remove(state)
	c := config{Dir: filepath.Join(dir, "history"), Limit: 100, Days: 30, DiskMiB: 512}
	if err = os.MkdirAll(c.Dir, 0700); err != nil {
		return err
	}
	h, err := openHistory(c)
	if err != nil {
		return fmt.Errorf("cannot open local history: %w", err)
	}
	defer h.db.Close()
	h.details = openIPArchive(c.Dir, detailedBytes)
	defer h.details.close()
	var p connection
	if b, e := os.ReadFile(filepath.Join(dir, "windows.json")); e == nil {
		if json.Unmarshal(b, &p) != nil || p.check() != nil {
			p = connection{}
		}
	} else if !os.IsNotExist(e) {
		return e
	}
	if p.Index == 0 {
		p.Port = 2055
	}
	l, err := net.Listen("tcp4", "127.0.0.1:0")
	if err != nil {
		return err
	}
	defer l.Close()
	d := &desktop{dir: dir, store: h, quit: make(chan struct{}, 1), host: l.Addr().String(), key: newToken(), session: newToken()}
	d.configureLocked(p)
	defer d.shutdown()
	current := running{l.Addr().(*net.TCPAddr).Port, d.key}
	if err = saveJSON(state, current); err != nil {
		return err
	}
	defer os.Remove(state)
	srv := &http.Server{Handler: d, ReadHeaderTimeout: 5 * time.Second, ReadTimeout: 15 * time.Second, WriteTimeout: 45 * time.Second, IdleTimeout: 60 * time.Second, MaxHeaderBytes: 16384}
	done := make(chan error, 1)
	go func() { done <- srv.Serve(l) }()
	if err = current.show(); err != nil {
		srv.Close()
		return fmt.Errorf("cannot open the default browser: %w", err)
	}
	timer := time.NewTicker(5 * time.Second)
	defer timer.Stop()
	for {
		select {
		case <-d.quit:
			ctx, cancel := context.WithTimeout(context.Background(), 8*time.Second)
			defer cancel()
			return srv.Shutdown(ctx)
		case err = <-done:
			return err
		case <-timer.C:
			d.mu.Lock()
			d.tryListenLocked()
			d.mu.Unlock()
		}
	}
}
func main() {
	runtime.GOMAXPROCS(2)
	debug.SetMemoryLimit(320 << 20)
	if err := desktopMain(); err != nil {
		if len(os.Args) < 2 || os.Args[1] != "--no-browser" {
			windows.MessageBox(0, windows.StringToUTF16Ptr(err.Error()), windows.StringToUTF16Ptr(appTitle), windows.MB_OK|windows.MB_ICONERROR)
		}
		os.Exit(1)
	}
}
