package clientlogin

import (
	"context"
	"encoding/json"
	"fmt"
	"net"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestPortableUbuntuProfile(t *testing.T) {
	root := t.TempDir()
	dir := filepath.Join(root, "登录器")
	if e := os.Mkdir(dir, 0700); e != nil {
		t.Fatal(e)
	}
	write := func(path string, b []byte) {
		if e := os.WriteFile(path, b, 0600); e != nil {
			t.Fatal(e)
		}
	}
	profile := filepath.Join(dir, "server.json")
	raw := []byte(`{"version":1,"ip":"203.0.113.5"}`)
	if src := os.Getenv("DFO_TEST_PUBLIC_PROFILE"); src != "" {
		var err error
		raw, err = os.ReadFile(src)
		if err != nil {
			t.Fatal(err)
		}
	}
	write(profile, raw)
	s, e := NewService(dir)
	if e != nil {
		t.Fatal(e)
	}
	if e = s.PrepareStartup(""); e != nil {
		t.Fatal(e)
	}
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Host != "203.0.113.5:5051" || r.Method != "GET" || r.URL.Path != "/api/launcher" {
			t.Error("unexpected request", r.Host, r.URL.Path)
			http.Error(w, "bad", 400)
			return
		}
		fmt.Fprint(w, `{"success":true,"status":"online","server_name":"Ubuntu simulation"}`)
	}))
	defer server.Close()
	api, e := s.api()
	if e != nil {
		t.Fatal(e)
	}
	tr := &http.Transport{DialContext: func(ctx context.Context, network, addr string) (net.Conn, error) {
		if addr != "203.0.113.5:5051" {
			return nil, fmt.Errorf("unexpected address %s", addr)
		}
		return (&net.Dialer{}).DialContext(ctx, "tcp", server.Listener.Addr().String())
	}}
	defer tr.CloseIdleConnections()
	api.hc.Transport = tr
	info, e := s.FetchInfo(context.Background())
	if e != nil || info.ServerName != "Ubuntu simulation" || info.Status != "online" {
		t.Fatal(info, e)
	}
	cfg, _ := s.Snapshot()
	payload, e := GamePayload(cfg, "sample", "")
	if e != nil || !strings.HasPrefix(payload, "3?203.0.113.5?7001?") {
		t.Fatal(payload, e)
	}
	t.Log("server.json -> 203.0.113.5:5051 GET /api/launcher via loopback mock -> online, cloud channel 7001")
	if e := s.SetRemember(true, "sample", "dummy"); e != nil {
		t.Fatal(e)
	}
	client := filepath.Join(root, "自选 客户端")
	if e = os.Mkdir(client, 0700); e != nil {
		t.Fatal(e)
	}
	exe := filepath.Join(client, "DFO.exe")
	write(exe, nil)
	write(filepath.Join(client, "Script.pvf"), nil)
	if e = s.PrepareStartup(exe); e != nil {
		t.Fatal(e)
	}
	cfg, _ = s.Snapshot()
	if !cfg.LocalDebug || cfg.ClientPath != exe || cfg.Username != "" || cfg.Password != "" || cfg.EffectiveServerAddr() != "http://127.0.0.1:5051" {
		t.Fatal("local override")
	}
	if _, e = launchConfig(cfg, dir); e == nil {
		t.Fatal("missing desk")
	}
	run := filepath.Join(root, "工作台", "单机", "runtime")
	if e = os.MkdirAll(run, 0700); e != nil {
		t.Fatal(e)
	}
	data, _ := json.Marshal(localSession{os.Getpid(), 27001, "ready"})
	write(filepath.Join(run, "local-session.json"), data)
	active, e := launchConfig(cfg, dir)
	if e != nil {
		t.Fatal(e)
	}
	payload, e = GamePayload(active, "sample", "")
	if e != nil || !strings.HasPrefix(payload, "3?127.0.0.1?27001?") {
		t.Fatal(payload, e)
	}
	if e = s.PrepareStartup(""); e != nil {
		t.Fatal(e)
	}
	cfg, _ = s.Snapshot()
	if cfg.LocalDebug || cfg.GamePort != "7001" || cfg.ClientPath != exe {
		t.Fatal("restore cloud")
	}
	for _, bad := range []string{"", `{"version":1,"ip":"127.0.0.1"}`, `{"version":1,"ip":"203.0.113.5:22"}`, `{"version":2,"ip":"203.0.113.5"}`} {
		write(profile, []byte(bad))
		if s.PrepareStartup("") == nil {
			t.Fatal(bad)
		}
	}
}

func TestPortableRunningDesk(t *testing.T) {
	dir := os.Getenv("DFO_TEST_ISOLATED_PLAYER")
	if dir == "" {
		t.Skip("requires isolated service")
	}
	if !localReady(dir) {
		t.Fatal("service unavailable")
	}
	cfg, e := launchConfig(DefaultConfig(), dir)
	if e != nil {
		t.Fatal(e)
	}
	root := t.TempDir()
	profile, e := os.ReadFile(os.Getenv("DFO_TEST_PUBLIC_PROFILE"))
	if e != nil {
		t.Fatal(e)
	}
	if e = os.WriteFile(filepath.Join(root, "server.json"), profile, 0600); e != nil {
		t.Fatal(e)
	}
	svc, e := NewService(root)
	if e != nil {
		t.Fatal(e)
	}
	if e = svc.PrepareStartup(""); e != nil {
		t.Fatal(e)
	}
	api, e := svc.api()
	if e != nil {
		t.Fatal(e)
	}
	tr := &http.Transport{DialContext: func(ctx context.Context, network, addr string) (net.Conn, error) {
		if addr != "203.0.113.5:5051" {
			return nil, fmt.Errorf("unexpected request %s", addr)
		}
		return (&net.Dialer{}).DialContext(ctx, "tcp", "127.0.0.1:5051")
	}}
	defer tr.CloseIdleConnections()
	api.hc.Transport = tr
	info, e := svc.FetchInfo(context.Background())
	if e != nil || info.Status != "online" {
		t.Fatal(e, info)
	}
	t.Log("real 5051 in simulation", api.Base, "status", info.Status)
	t.Log("real local session", cfg.EffectiveServerAddr(), "channel", cfg.GamePort)
}
