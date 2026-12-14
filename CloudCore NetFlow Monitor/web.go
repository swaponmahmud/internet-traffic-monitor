package main

import (
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/sha256"
	"crypto/subtle"
	"crypto/tls"
	"crypto/x509"
	"crypto/x509/pkix"
	"embed"
	"encoding/json"
	"encoding/pem"
	"errors"
	"fmt"
	"log"
	"math/big"
	"net"
	"net/http"
	"net/netip"
	"os"
	"strings"
	"time"
)

//go:embed web/*
var assets embed.FS

func serverCertificate(c config) (*tls.Config, error) {
	certFile, keyFile := c.Dir+"/server.crt", c.Dir+"/server.key"
	if _, err := os.Stat(certFile); errors.Is(err, os.ErrNotExist) {
		key, e := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
		if e != nil {
			return nil, e
		}
		serial, e := rand.Int(rand.Reader, new(big.Int).Lsh(big.NewInt(1), 128))
		if e != nil {
			return nil, e
		}
		info := &x509.Certificate{SerialNumber: serial, Subject: pkix.Name{Organization: []string{publisher}, CommonName: "CloudCore NetFlow Monitor"}, IPAddresses: []net.IP{net.ParseIP(c.Host)}, NotBefore: time.Now().Add(-time.Hour), NotAfter: time.Now().AddDate(2, 0, 0), KeyUsage: x509.KeyUsageDigitalSignature, ExtKeyUsage: []x509.ExtKeyUsage{x509.ExtKeyUsageServerAuth}}
		der, e := x509.CreateCertificate(rand.Reader, info, info, &key.PublicKey, key)
		if e != nil {
			return nil, e
		}
		kb, e := x509.MarshalECPrivateKey(key)
		if e != nil {
			return nil, e
		}
		if e = os.WriteFile(keyFile, pem.EncodeToMemory(&pem.Block{Type: "EC PRIVATE KEY", Bytes: kb}), 0600); e != nil {
			return nil, e
		}
		if e = os.WriteFile(certFile, pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE", Bytes: der}), 0600); e != nil {
			return nil, e
		}
	}
	pair, err := tls.LoadX509KeyPair(certFile, keyFile)
	if err != nil {
		return nil, err
	}
	log.Printf("HTTPS certificate SHA256 %X", sha256.Sum256(pair.Certificate[0]))
	return &tls.Config{MinVersion: tls.VersionTLS12, Certificates: []tls.Certificate{pair}}, nil
}
func send(w http.ResponseWriter, v any) {
	w.Header().Set("Content-Type", "application/json")
	json.NewEncoder(w).Encode(v)
}
func dashboard(h *history, s *stats, platform, controls string) http.Handler {
	c := h.cfg
	mux := http.NewServeMux()
	mux.HandleFunc("GET /api/status", func(w http.ResponseWriter, r *http.Request) {
		var detailBudget int
		var detailFailed bool
		if h.details != nil {
			detailBudget = detailedBytes
			detailFailed = h.details.failed.Load()
		}
		send(w, map[string]any{"publisher": publisher, "url": website, "version": version, "now": time.Now().Unix(), "links": c.Names, "pins": sortedPins(c), "days": c.Days, "limit": c.Limit, "disk": c.DiskMiB, "threshold": c.Alert,
			"detailBudget": detailBudget, "detailFailed": detailFailed,
			"packets": s.Packets.Load(), "records": s.Records.Load(), "last": s.Last.Load(), "matched": s.LastMatch.Load(), "unmatched": s.Unmatched.Load(), "invalid": s.Malformed.Load(), "missing": s.Missing.Load(), "unsupported": s.Unsupported.Load(), "rejected": s.Rejected.Load(), "lost": s.LostMinutes.Load()})
	})
	gate := make(chan struct{}, 1)
	mux.HandleFunc("GET /api/report", func(w http.ResponseWriter, r *http.Request) {
		q := r.URL.Query()
		link, order := q.Get("link"), q.Get("order")
		found := false
		for _, name := range c.Names {
			if name == link {
				found = true
			}
		}
		p, ok := periods[q.Get("range")]
		var ip netip.Addr
		if raw := q.Get("ip"); raw != "" {
			ip, _ = netip.ParseAddr(raw)
			if !ip.IsGlobalUnicast() || ip.Zone() != "" {
				ok = false
			}
		}
		if !found || !ok || (order != "rx" && order != "tx") {
			http.Error(w, "Invalid interface, range or IP address", 400)
			return
		}
		select {
		case gate <- struct{}{}:
			defer func() { <-gate }()
		case <-r.Context().Done():
			return
		case <-time.After(6 * time.Second):
			http.Error(w, "Report busy. Retry shortly.", 503)
			return
		}
		result, err := h.query(r.Context(), link, order, p, ip.Unmap(), time.Now())
		if err != nil {
			log.Print("report: ", err)
			http.Error(w, "History unavailable", 500)
			return
		}
		send(w, result)
	})
	mux.HandleFunc("GET /", func(w http.ResponseWriter, r *http.Request) {
		path := r.URL.Path
		if path == "/" {
			path = "/index.html"
		}
		if path != "/index.html" && path != "/style.css" && path != "/curve.js" && path != "/app.js" {
			http.NotFound(w, r)
			return
		}
		raw, e := assets.ReadFile("web" + path)
		if e != nil {
			http.NotFound(w, r)
			return
		}
		if path == "/index.html" {
			w.Header().Set("Content-Type", "text/html; charset=utf-8")
			raw = []byte(strings.NewReplacer("{{PUBLISHER}}", publisher, "{{URL}}", website, "{{VERSION}}", version, "{{PLATFORM}}", platform, "{{CONTROLS}}", controls).Replace(string(raw)))
		} else if path == "/style.css" {
			w.Header().Set("Content-Type", "text/css")
		} else {
			w.Header().Set("Content-Type", "text/javascript; charset=utf-8")
		}
		w.Write(raw)
	})
	return mux
}

func responseHeaders(w http.ResponseWriter) {
	w.Header().Set("Cache-Control", "no-store")
	w.Header().Set("Content-Security-Policy", "default-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'")
	w.Header().Set("Referrer-Policy", "no-referrer")
	w.Header().Set("X-Content-Type-Options", "nosniff")
}

func handler(h *history, s *stats) http.Handler {
	c := h.cfg
	mux := dashboard(h, s, "Linux x86-64", "")
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		responseHeaders(w)
		remote, err := netip.ParseAddrPort(r.RemoteAddr)
		if err != nil || !c.Admin.Contains(remote.Addr().Unmap()) {
			http.Error(w, "Access restricted to the management network", 403)
			return
		}
		username, pw, ok := r.BasicAuth()
		hash := sha256.Sum256([]byte(pw))
		if !ok || username != "monitor" || subtle.ConstantTimeCompare(hash[:], c.Secret[:]) != 1 {
			w.Header().Set("WWW-Authenticate", fmt.Sprintf("Basic realm=%q", "CloudCore NetFlow"))
			http.Error(w, "Sign in as monitor", 401)
			return
		}
		mux.ServeHTTP(w, r)
	})
}
