package logininfo

import (
	"dnflocal-launcher/internal/testutil"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"dnflocal-launcher/internal/config"
)

func fixture(t *testing.T, mode string, jsonText string, dllBytes []byte) (*config.Config, string) {
	t.Helper()
	root := testutil.TempDir(t)
	clientDir := filepath.Join(root, "client")
	if err := os.MkdirAll(clientDir, 0o755); err != nil {
		t.Fatal(err)
	}
	if dllBytes == nil {
		dllBytes = []byte("original-dll-fixture")
	}
	if err := os.WriteFile(filepath.Join(clientDir, DLLName), dllBytes, 0o644); err != nil {
		t.Fatal(err)
	}
	jsonPath := filepath.Join(root, "login-info.json")
	if err := os.WriteFile(jsonPath, []byte(jsonText), 0o644); err != nil {
		t.Fatal(err)
	}
	cfg := &config.Config{
		Client: config.ClientConfig{Dir: clientDir},
		LoginInfo: config.LoginInfoConfig{
			Mode:     mode,
			JSONFile: jsonPath,
			MaxBytes: 4096,
		},
	}
	return cfg, clientDir
}

func TestPreparePassthroughCompactAndNul(t *testing.T) {
	cfg, clientDir := fixture(t, config.LoginModePassthrough, " { \"a\": 1 } ", nil)
	info, err := Prepare(cfg)
	if err != nil {
		t.Fatalf("Prepare: %v", err)
	}
	if info.CompactBytes != 7 || info.BufferBytes != 8 {
		t.Fatalf("sizes compact=%d buffer=%d, want 7/8", info.CompactBytes, info.BufferBytes)
	}
	if info.ProxyActive {
		t.Fatalf("passthrough must not mark proxy active")
	}
	if info.DLLPath != filepath.Join(clientDir, DLLName) {
		t.Fatalf("DLLPath=%q", info.DLLPath)
	}
	if len(info.DLLSHA256) != 64 || len(info.JSONSHA256) != 64 {
		t.Fatalf("hash lengths wrong: dll=%d json=%d", len(info.DLLSHA256), len(info.JSONSHA256))
	}
}

func TestPrepareRejectsNonObjectAndOversize(t *testing.T) {
	cfg, _ := fixture(t, config.LoginModePassthrough, `[1,2,3]`, nil)
	if _, err := Prepare(cfg); err == nil || !strings.Contains(err.Error(), "object") {
		t.Fatalf("expected object error, got %v", err)
	}

	big := `{"k":"` + strings.Repeat("a", 5000) + `"}`
	cfg, _ = fixture(t, config.LoginModePassthrough, big, nil)
	if _, err := Prepare(cfg); err == nil || !strings.Contains(err.Error(), "exceeds") {
		t.Fatalf("expected size error, got %v", err)
	}
}

func TestPrepareRequiresOriginalDLLAndProxyMatch(t *testing.T) {
	cfg, _ := fixture(t, config.LoginModePassthrough, `{}`, nil)
	cfg.Client.Dir = filepath.Join(testutil.TempDir(t), "empty-client")
	if _, err := Prepare(cfg); err == nil || !strings.Contains(err.Error(), "has no "+DLLName) {
		t.Fatalf("expected missing DLL error, got %v", err)
	}

	// Proxy mode must refuse a proxy that is not deployed (hash mismatch).
	cfg, clientDir := fixture(t, config.LoginModeProxyDLL, `{}`, []byte("original"))
	proxyPath := filepath.Join(testutil.TempDir(t), DLLName)
	if err := os.WriteFile(proxyPath, []byte("proxy"), 0o644); err != nil {
		t.Fatal(err)
	}
	cfg.LoginInfo.ProxyDLL = proxyPath
	if _, err := Prepare(cfg); err == nil || !strings.Contains(err.Error(), "not the configured proxy") {
		t.Fatalf("expected hash mismatch error, got %v", err)
	}

	// Once the working copy contains the proxy bytes, proxy mode validates.
	if err := os.WriteFile(filepath.Join(clientDir, DLLName), []byte("proxy"), 0o644); err != nil {
		t.Fatal(err)
	}
	info, err := Prepare(cfg)
	if err != nil {
		t.Fatalf("proxy Prepare: %v", err)
	}
	if !info.ProxyActive {
		t.Fatalf("ProxyActive=false, want true")
	}
}
