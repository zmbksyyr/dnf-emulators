package clientlogin

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestPortableAccountAndTargets(t *testing.T) {
	root := t.TempDir()
	path := filepath.Join(root, "player.dpapi")
	a, e := localPlayer(path)
	if e != nil {
		t.Fatal(e)
	}
	b, e := localPlayer(path)
	if e != nil || a != b || len(a) != 32 {
		t.Fatal("vault round trip")
	}
	data, _ := os.ReadFile(path)
	if strings.Contains(string(data), a) {
		t.Fatal("clear password")
	}
	cfg := DefaultConfig()
	if cfg.EffectiveServerAddr() != "http://127.0.0.1:5051" {
		t.Fatal("local default")
	}
	cfg.Password = "test-only"
	cfg.RememberPassword = true
	if e := SaveConfig(root, cfg); e != nil {
		t.Fatal(e)
	}
	svc, e := NewService(root)
	if e != nil {
		t.Fatal(e)
	}
	for _, bad := range []string{"127.0.0.1", "0.0.0.0", "10.1.2.3:65536", "10.1.2.3:0", "10.1.2.3/abc", "admin@10.1.2.3", "10.1.2.3:"} {
		if svc.SetServerAddress(bad) == nil {
			t.Fatal(bad)
		}
	}
	if e := svc.SetServerAddress("192.0.2.1:8090"); e != nil {
		t.Fatal(e)
	}
	cfg, _ = svc.Snapshot()
	if cfg.Password != "" || cfg.RememberPassword || cfg.LocalDebug {
		t.Fatal("cross-target password")
	}
	if e := svc.SetAppSettings(false, false, true); e != nil {
		t.Fatal(e)
	}
	cfg, e = LoadConfig(root)
	if e != nil || cfg.EffectiveServerAddr() != "http://127.0.0.1:5051" || cfg.ServerAddr != "http://192.0.2.1:8090" {
		t.Fatal("portable target")
	}
}
