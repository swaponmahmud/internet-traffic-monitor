package main

import (
	"context"
	"encoding/hex"
	"errors"
	"fmt"
	"log"
	"net"
	"net/http"
	"net/netip"
	"os"
	"os/signal"
	"regexp"
	"runtime"
	"sort"
	"strconv"
	"strings"
	"sync/atomic"
	"syscall"
	"time"
)

const publisher = "CloudCoreSoft"
const website = "https://cloudcoresoft.com/"
const version = "1.1.0"

type config struct {
	Dir, HTTPS, UDP, Host       string
	Exporter                    netip.Addr
	Admin                       netip.Prefix
	Secret                      [32]byte
	Links                       map[uint32]string
	Names                       []string
	Pins                        map[netip.Addr]bool
	Limit, Days, DiskMiB, Alert int
}

func env(key, fallback string) string {
	if v := os.Getenv(key); v != "" {
		return v
	}
	return fallback
}
func configuration() (c config, err error) {
	c.Dir = env("FLOW_DATA", "/data")
	c.HTTPS = env("FLOW_HTTPS", ":8443")
	c.UDP = env("FLOW_UDP", ":2055")
	c.Host = os.Getenv("FLOW_HOST")
	if _, err = netip.ParseAddr(c.Host); err != nil {
		return c, errors.New("FLOW_HOST must be the container IP")
	}
	c.Exporter, err = netip.ParseAddr(os.Getenv("FLOW_EXPORTER"))
	if err != nil || !c.Exporter.IsGlobalUnicast() {
		return c, errors.New("set FLOW_EXPORTER to the router's veth gateway IP")
	}
	c.Admin, err = netip.ParsePrefix(os.Getenv("FLOW_ADMIN_CIDR"))
	if err != nil || c.Admin.Bits() == 0 {
		return c, errors.New("set a restricted FLOW_ADMIN_CIDR")
	}
	secret, e := hex.DecodeString(os.Getenv("FLOW_AUTH_HASH"))
	if e != nil || len(secret) != len(c.Secret) {
		return c, errors.New("set FLOW_AUTH_HASH with the offline setup page")
	}
	copy(c.Secret[:], secret)
	c.Links = map[uint32]string{}
	seen := map[string]bool{}
	valid := regexp.MustCompile("^[A-Za-z0-9._ -]{1,40}$")
	for _, entry := range strings.Split(os.Getenv("FLOW_INTERFACES"), ",") {
		name, num, _ := strings.Cut(entry, "=")
		name = strings.TrimSpace(name)
		idx, e := strconv.ParseUint(strings.TrimSpace(num), 10, 32)
		if e != nil || idx == 0 || !valid.MatchString(name) || seen[name] || c.Links[uint32(idx)] != "" || len(c.Links) >= 8 {
			return c, errors.New("FLOW_INTERFACES must contain 1-8 distinct label=ifIndex pairs")
		}
		c.Links[uint32(idx)] = name
		seen[name] = true
		c.Names = append(c.Names, name)
	}
	c.Pins = map[netip.Addr]bool{}
	for _, s := range strings.Split(os.Getenv("FLOW_PIN"), ",") {
		if s == "" {
			continue
		}
		ip, e := netip.ParseAddr(strings.TrimSpace(s))
		if e != nil || !ip.IsGlobalUnicast() || len(c.Pins) >= 64 {
			return c, errors.New("invalid FLOW_PIN IP or over 64 entries")
		}
		c.Pins[ip.Unmap()] = true
	}
	for _, p := range []struct {
		key         string
		dst         *int
		def, lo, hi int
	}{
		{"FLOW_TOP", &c.Limit, 100, 100, 1000}, {"FLOW_DAYS", &c.Days, 30, 1, 30}, {"FLOW_DISK_MIB", &c.DiskMiB, 512, 64, 32768}, {"FLOW_ALERT_MBPS", &c.Alert, 0, 0, 1000000}} {
		n, e := strconv.Atoi(env(p.key, strconv.Itoa(p.def)))
		if e != nil || n < p.lo || n > p.hi {
			return c, fmt.Errorf("invalid %s", p.key)
		}
		*p.dst = n
	}
	return c, nil
}

type stats struct {
	Packets, Records, Unmatched, Malformed, Missing, Unsupported, Rejected, LostMinutes, Last, LastMatch atomic.Int64
}
type batch struct {
	ts      int64
	buckets map[string]*bucket
}

func (batch batch) ingest(f flow, c config) bool {
	hit := false
	add := func(idx uint32, ip netip.Addr, v totals) {
		label, ok := c.Links[idx]
		if !ok || !ip.IsGlobalUnicast() {
			return
		}
		b := batch.buckets[label]
		if b == nil {
			b = newBucket()
			batch.buckets[label] = b
		}
		b.record(ip, v, c.Pins)
		hit = true
	}
	add(f.in, f.src, totals{RX: f.bytes})
	add(f.out, f.dst, totals{TX: f.bytes})
	return hit
}
func collect(sock *net.UDPConn, h *history, s *stats) error {
	// One UDP reader owns all maps. SQLite and ranking run off the receive path.
	writes := make(chan batch, 2)
	finish := make(chan struct{})
	go func() {
		defer close(finish)
		for w := range writes {
			if err := h.save(w.ts, w.buckets); err != nil {
				s.LostMinutes.Add(1)
				log.Println("history write failed:", err)
			}
		}
	}()
	cur := batch{time.Now().Unix() / 60 * 60, map[string]*bucket{}}
	defer func() {
		if len(cur.buckets) > 0 {
			writes <- cur
		}
		close(writes)
		<-finish
	}()
	var dec decoder
	buf := make([]byte, 65535)
	next := time.Time{}
	var currentTime int64
	matched := false
	emit := func(f flow) {
		s.Records.Add(1)
		if cur.ingest(f, h.cfg) {
			matched = true
		} else {
			s.Unmatched.Add(1)
		}
	}
	for {
		now := time.Now()
		if !now.Before(next) {
			next = now.Add(time.Second)
			sock.SetReadDeadline(next)
		}
		n, src, err := sock.ReadFromUDPAddrPort(buf)
		now = time.Now()
		if ts := now.Unix() / 60 * 60; ts != cur.ts {
			select {
			case writes <- cur:
			default:
				s.LostMinutes.Add(1)
				log.Print("history queue full")
			}
			cur = batch{ts, map[string]*bucket{}}
		}
		if errors.Is(err, os.ErrDeadlineExceeded) {
			continue
		}
		if err != nil {
			return err
		}
		if src.Addr().Unmap() != h.cfg.Exporter {
			s.Rejected.Add(1)
			continue
		}
		currentTime = now.Unix()
		s.Packets.Add(1)
		s.Last.Store(currentTime)
		matched = false
		if err := dec.decode(buf[:n], src.Port(), now, emit); err != nil {
			s.Malformed.Add(1)
		}
		if matched {
			s.LastMatch.Store(currentTime)
		}
		s.Missing.Store(dec.unknown)
		s.Unsupported.Store(dec.unsupported)
	}
}

func run(c config) error {
	if err := os.MkdirAll(c.Dir, 0700); err != nil {
		return err
	}
	h, err := openHistory(c)
	if err != nil {
		return err
	}
	defer h.db.Close()
	cert, err := serverCertificate(c)
	if err != nil {
		return err
	}
	udpAddr, err := net.ResolveUDPAddr("udp", c.UDP)
	if err != nil {
		return err
	}
	sock, err := net.ListenUDP("udp", udpAddr)
	if err != nil {
		return err
	}
	defer sock.Close()
	_ = sock.SetReadBuffer(8 << 20)
	s := &stats{}
	server := &http.Server{Addr: c.HTTPS, Handler: handler(h, s), TLSConfig: cert, ReadHeaderTimeout: 6 * time.Second, IdleTimeout: 60 * time.Second, WriteTimeout: 45 * time.Second, MaxHeaderBytes: 16384}
	stopped, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	reader := make(chan error, 1)
	web := make(chan error, 1)
	go func() { reader <- collect(sock, h, s) }()
	go func() { web <- server.ListenAndServeTLS("", "") }()
	log.Printf("CloudCore NetFlow Monitor %s (%s/%s), IPFIX %s, HTTPS %s", version, runtime.GOOS, runtime.GOARCH, c.UDP, c.HTTPS)
	select {
	case <-stopped.Done():
	case err = <-web:
	case err = <-reader:
		reader = nil
	}
	sock.Close()
	timeout, cancel := context.WithTimeout(context.Background(), 8*time.Second)
	defer cancel()
	_ = server.Shutdown(timeout)
	if reader != nil {
		<-reader
	}
	return err
}
func runCLI() {
	if len(os.Args) > 1 && os.Args[1] == "--about" {
		fmt.Printf("CloudCore NetFlow Monitor %s\nPublisher: %s\n%s\n", version, publisher, website)
		return
	}
	c, err := configuration()
	if err != nil {
		log.Fatal(err)
	}
	if err = run(c); err != nil {
		log.Fatal(err)
	}
}
func sortedPins(c config) []string {
	pins := []string{}
	for k := range c.Pins {
		pins = append(pins, k.String())
	}
	sort.Strings(pins)
	return pins
}
