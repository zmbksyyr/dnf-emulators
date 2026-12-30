package main

import (
	"crypto/rand"
	"crypto/sha256"
	"crypto/tls"
	"encoding/hex"
	"encoding/json"
	"errors"
	"io"
	"net"
	"net/http"
	"net/url"
	"os"
	"path/filepath"
	"strings"

	"dnf90.local/gateway/internal/management"
	"dnf90.local/gateway/internal/servicehttp"
	"github.com/go-sql-driver/mysql"
)

func readTemplate(path string, dst any) error {
	f, err := os.Open(path)
	if err != nil {
		return err
	}
	defer f.Close()
	decoder := json.NewDecoder(io.LimitReader(f, 65537))
	decoder.DisallowUnknownFields()
	if decoder.Decode(dst) != nil || decoder.Decode(new(any)) != io.EOF {
		return errors.New("invalid GM configuration template")
	}
	return nil
}

func writePrivateJSON(path string, value any) error {
	f, err := os.OpenFile(path, os.O_WRONLY|os.O_CREATE|os.O_EXCL, 0600)
	if err != nil {
		return err
	}
	enc := json.NewEncoder(f)
	enc.SetIndent("", "  ")
	if err := enc.Encode(value); err != nil {
		f.Close()
		return err
	}
	return f.Close()
}

func newSecret() string {
	var key [32]byte
	rand.Read(key[:])
	return hex.EncodeToString(key[:])
}

func hashString(s string) string {
	v := sha256.Sum256([]byte(s))
	return hex.EncodeToString(v[:])
}

// Both services run on the same host in the local profile. The private
// management listener authenticates GMService with a dedicated service token.
func checkPair(path string, c config) error {
	mg, err := management.ReadConfig(filepath.Join(filepath.Dir(path), "management.json"))
	if err != nil {
		return err
	}
	return matchPair(c, mg)
}

func matchPair(c config, m management.Config) error {
	if m.Backend != "s5a3" || c.CatalogMode != "local" || m.Catalog == nil || c.Gateway.URL != "http://"+m.Listen || m.Catalog.URL != "http://"+c.CatalogListen ||
		c.Listen == m.Listen || c.CatalogListen == m.Listen || m.ServiceToken != c.Gateway.Token || m.Catalog.Token != c.CatalogToken || m.PVFSHA256 != c.Gateway.PVFSHA256 || m.PVFSHA256 != m.Catalog.PVFSHA256 {
		return errors.New("local GM peer settings are inconsistent")
	}
	return nil
}

func prepareConfig(root, state, pvf string) (string, error) {
	if state == "" || pvf == "" {
		return "", errors.New("-prepare requires -state and -pvf")
	}
	root, err := filepath.Abs(root)
	if err != nil {
		return "", err
	}
	state, err = filepath.Abs(state)
	if err != nil {
		return "", err
	}
	if rel, err := filepath.Rel(root, state); err == nil && filepath.IsLocal(rel) {
		return "", errors.New("keep GM private configuration outside the source tree")
	}
	pvf, err = filepath.Abs(pvf)
	if err != nil {
		return "", err
	}
	var c config
	var m management.Config
	if err := readTemplate(filepath.Join(root, "gm", "services", "gmservice.example.json"), &c); err != nil {
		return "", err
	}
	if err := readTemplate(filepath.Join(root, "server", "gateway", "config", "management.example.json"), &m); err != nil {
		return "", err
	}
	if m.Catalog == nil || m.Backend != "s5a3" || c.CatalogMode != "local" {
		return "", errors.New("local GM templates required")
	}
	dsn, admin, password := os.Getenv("DNFBRIDGE_ACCOUNT_API_DSN"), os.Getenv("DNFBRIDGE_PLAYER_ADMIN_SECRET"), os.Getenv("MO90_GM_PASSWORD")
	db, err := mysql.ParseDSN(dsn)
	if err != nil || db.DBName == "" || !db.ParseTime || db.MultiStatements {
		return "", errors.New("DNFBRIDGE_ACCOUNT_API_DSN needs a database, parseTime=true and multiStatements disabled")
	}
	if len(admin) < 32 || len(strings.TrimSpace(password)) < 32 || password == admin || password == db.Passwd {
		return "", errors.New("use distinct DNFBRIDGE_PLAYER_ADMIN_SECRET and MO90_GM_PASSWORD of at least 32 bytes")
	}
	f, err := os.Open(pvf)
	if err != nil {
		return "", err
	}
	h := sha256.New()
	n, err := io.Copy(h, f)
	f.Close()
	if err != nil || n == 0 {
		return "", errors.New("cannot read local PVF")
	}
	digest := hex.EncodeToString(h.Sum(nil))
	c.PVFPath = pvf
	c.WebRoot = filepath.Join(root, "gm", "web", "dist")
	c.PVFIndexPath = filepath.Join(state, "index", "catalog.pvfidx")
	c.ItemIndexPath = filepath.Join(state, "index", "items.json")
	c.QueuePath = filepath.Join(state, "queue.json")
	c.SessionStorePath = filepath.Join(state, "sessions.json")
	c.PVFModeStatePath = filepath.Join(state, "pvf-mode.json")
	c.LoginKeySHA256 = hashString(password)
	c.Gateway.Token, c.CatalogToken = newSecret(), newSecret()
	c.Gateway.PVFSHA256 = digest
	m.LoginKeySHA256 = hashString(newSecret()) // private endpoint has no browser login
	m.RegistrationDSN, m.RepositoryDSN = dsn, dsn
	m.Databases = []string{db.DBName}
	m.GameToken = admin
	m.PVFSHA256, m.Catalog.PVFSHA256 = digest, digest
	m.ServiceToken, m.Catalog.Token = c.Gateway.Token, c.CatalogToken
	if err := c.validate(); err != nil {
		return "", err
	}
	if err := m.Validate(); err != nil {
		return "", err
	}
	if _, err := servicehttp.New(c.Gateway); err != nil {
		return "", err
	}
	if err := matchPair(c, m); err != nil {
		return "", err
	}
	if err := os.MkdirAll(filepath.Dir(state), 0700); err != nil {
		return "", err
	}
	if err := os.Mkdir(state, 0700); err != nil {
		return "", err
	}
	if err := writePrivateJSON(filepath.Join(state, "gmservice.json"), c); err != nil {
		return "", err
	}
	if err := writePrivateJSON(filepath.Join(state, "management.json"), m); err != nil {
		return "", err
	}
	return digest, nil
}

func checkWebRoot(c config) error {
	if fi, err := os.Stat(filepath.Join(c.WebRoot, "index.html")); err != nil || c.WebRoot == "" || !fi.Mode().IsRegular() {
		return errors.New("missing console index.html in configured webRoot")
	}
	if c.TLSCertificate != "" {
		if _, err := tls.LoadX509KeyPair(c.TLSCertificate, c.TLSKey); err != nil {
			return errors.New("invalid GM TLS key pair")
		}
	}
	return nil
}

// The direct HTTP console is bound to its configured loopback host and port.
// Keep the existing same-origin, session and CSRF validation in gmtool.
func consoleHostGuard(origin string, next http.Handler) http.Handler {
	u, err := url.Parse(origin)
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if err != nil || !strings.EqualFold(r.Host, u.Host) {
			http.Error(w, "invalid console host", http.StatusForbidden)
			return
		}
		next.ServeHTTP(w, r)
	})
}

func serveConsole(c config, server *http.Server, ln net.Listener) error {
	server.Handler = consoleHostGuard(c.PublicOrigin, server.Handler)
	if c.TLSCertificate != "" {
		server.TLSConfig = &tls.Config{MinVersion: tls.VersionTLS12}
		return server.ServeTLS(ln, c.TLSCertificate, c.TLSKey)
	}
	return server.Serve(ln)
}
