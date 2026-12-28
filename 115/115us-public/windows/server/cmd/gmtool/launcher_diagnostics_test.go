package main

import (
	"bytes"
	"encoding/base64"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"net/url"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"testing"
	"time"
)

func diagnosticFixture(t *testing.T) *server {
	t.Helper()
	return &server{paths: paths{root: t.TempDir()}, sessions: newSessionStore()}
}

func writeDiagnosticFixture(t *testing.T, s *server, rel string, data []byte) string {
	t.Helper()
	p := filepath.Join(s.paths.root, filepath.FromSlash(rel))
	if err := os.MkdirAll(filepath.Dir(p), 0700); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(p, data, 0600); err != nil {
		t.Fatal(err)
	}
	return p
}

func TestDiagnosticDiscoverySessionAndBoundary(t *testing.T) {
	s := diagnosticFixture(t)
	old := writeDiagnosticFixture(t, s, "runtime/wireprobe/events.jsonl", []byte("old\n"))
	_ = os.Chtimes(old, time.Unix(1, 0), time.Unix(1, 0))
	current := writeDiagnosticFixture(t, s, "runtime/sessions/launch_20261022/events.jsonl", []byte("session\n"))
	writeDiagnosticFixture(t, s, "runtime/storage/secret.jsonl", []byte("secret"))
	files, issues, truncated := s.discoverDiagnosticLogs()
	if len(issues) != 0 || truncated {
		t.Fatalf("issues=%v truncated=%v", issues, truncated)
	}
	found := false
	for _, f := range files {
		if f.Rel == "runtime/sessions/launch_20261022/events.jsonl" {
			found = f.Exists
		}
		if strings.Contains(f.Rel, "storage") {
			t.Fatalf("storage leaked: %+v", f)
		}
	}
	if !found {
		t.Fatal("session not discovered")
	}
	if p, ok := s.resolveLogFile("events.jsonl"); !ok || p != current {
		t.Fatalf("alias=%s %v", p, ok)
	}
	for _, name := range []string{"runtime/../../secret.log", "runtime/storage/x.jsonl", "runtime/a/../../../x.log", "C:/secret.log", "runtime/a:secret.log"} {
		if _, ok := s.resolveLogFile(name); ok {
			t.Fatalf("unsafe path allowed: %s", name)
		}
	}
	outside := t.TempDir()
	_ = os.WriteFile(filepath.Join(outside, "secret.log"), []byte("secret"), 0600)
	if err := os.Symlink(outside, filepath.Join(s.paths.root, "runtime", "link")); err == nil {
		if _, ok := s.resolveLogFile("runtime/link/secret.log"); ok {
			t.Fatal("symlink escaped root")
		}
	}
}

func TestDiagnosticPagedReadPreservesBytesAndAppends(t *testing.T) {
	s := diagnosticFixture(t)
	name := "runtime/sessions/launch_a/events.jsonl"
	// Long lines and invalid UTF-8 must survive, unlike text-tail responses.
	data := append(bytes.Repeat([]byte("x"), 1100000), 0xff, '\n')
	p := writeDiagnosticFixture(t, s, name, data)
	read := func(q url.Values) (int, map[string]any) {
		r := httptest.NewRecorder()
		s.handleDiagnosticRead(r, httptest.NewRequest("GET", "/api/logs/read?"+q.Encode(), nil))
		var v map[string]any
		if e := json.Unmarshal(r.Body.Bytes(), &v); e != nil {
			t.Fatal(e)
		}
		return r.Code, v
	}
	q := url.Values{"file": {name}}
	code, first := read(q)
	if code != 200 {
		t.Fatal(code, first)
	}
	a, e := base64.StdEncoding.DecodeString(first["data_base64"].(string))
	if e != nil {
		t.Fatal(e)
	}
	f, e := os.OpenFile(p, os.O_APPEND|os.O_WRONLY, 0600)
	if e != nil {
		t.Fatal(e)
	}
	_, _ = f.WriteString("appended")
	_ = f.Close()
	q.Set("offset", strconv.Itoa(len(a)))
	q.Set("end", strconv.Itoa(len(data)))
	q.Set("snapshot", first["snapshot"].(string))
	code, last := read(q)
	if code != 200 {
		t.Fatal(code, last)
	}
	b, e := base64.StdEncoding.DecodeString(last["data_base64"].(string))
	if e != nil {
		t.Fatal(e)
	}
	if !bytes.Equal(append(a, b...), data) || last["eof"] != true {
		t.Fatal("raw snapshot corrupted")
	}
	_ = os.WriteFile(p, bytes.Repeat([]byte("z"), len(data)), 0600)
	if code, _ = read(q); code != 409 {
		t.Fatalf("rotation not rejected: %d", code)
	}
}

func TestDiagnosticReadBeyond64MB(t *testing.T) {
	s := diagnosticFixture(t)
	name := "runtime/sessions/launch_old/events.jsonl"
	p := writeDiagnosticFixture(t, s, name, []byte("begin\n"))
	f, e := os.OpenFile(p, os.O_WRONLY, 0600)
	if e != nil {
		t.Fatal(e)
	}
	if e = f.Truncate(65 << 20); e != nil {
		t.Fatal(e)
	}
	_, _ = f.WriteAt([]byte("last\n"), (65<<20)-5)
	_ = f.Close()
	r := httptest.NewRecorder()
	s.handleDiagnosticRead(r, httptest.NewRequest("GET", "/api/logs/read?file="+url.QueryEscape(name), nil))
	var v map[string]any
	_ = json.Unmarshal(r.Body.Bytes(), &v)
	if r.Code != 200 || v["end"] != float64(65<<20) {
		t.Fatalf("response %d: %v", r.Code, v["end"])
	}
	b, _ := base64.StdEncoding.DecodeString(v["data_base64"].(string))
	if !bytes.HasPrefix(b, []byte("begin\n")) {
		t.Fatal("read silently started at tail")
	}
}

func TestDiagnosticAuthAndReadOnly(t *testing.T) {
	s := diagnosticFixture(t)
	mux := http.NewServeMux()
	s.registerLauncherRoutes(mux)
	for _, path := range []string{"/api/logs/files", "/api/logs/read", "/api/logs/diagnostics", "/api/logs/config"} {
		r := httptest.NewRecorder()
		mux.ServeHTTP(r, httptest.NewRequest("GET", path, nil))
		if r.Code != 401 {
			t.Fatalf("%s unauthorized=%d", path, r.Code)
		}
	}
	for _, handler := range []http.HandlerFunc{s.handleLogFiles, s.handleDiagnosticRead, s.handleDiagnostics, s.handleDiagnosticConfig} {
		r := httptest.NewRecorder()
		handler(r, httptest.NewRequest("POST", "/", nil))
		if r.Code != 405 {
			t.Fatalf("mutation method=%d", r.Code)
		}
	}
}

func TestDiagnosticConfigRedaction(t *testing.T) {
	s := diagnosticFixture(t)
	writeDiagnosticFixture(t, s, "runtime/storage/local.json", []byte(`{"driver":"sqlite","sqlite_path":"db.sqlite3","password":"secret1","env":{"GM_BRIDGE_TOKEN":"secret2"},"args":["--password","secret3"]}`))
	r := httptest.NewRecorder()
	s.handleDiagnosticConfig(r, httptest.NewRequest("GET", "/api/logs/config?file=runtime/storage/local.json", nil))
	if r.Code != 200 || strings.Contains(r.Body.String(), "secret") || !strings.Contains(r.Body.String(), "sqlite") {
		t.Fatalf("redaction failed: %s", r.Body.String())
	}
}
