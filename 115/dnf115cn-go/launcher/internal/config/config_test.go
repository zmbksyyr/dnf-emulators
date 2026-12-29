package config

import (
	"dnflocal-launcher/internal/testutil"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func writeValidFixture(t *testing.T) (root, cfgPath string) {
	t.Helper()
	root = testutil.TempDir(t)
	clientDir := filepath.Join(root, "client")
	configDir := filepath.Join(root, "configs")
	binDir := filepath.Join(root, "bin")
	for _, d := range []string{clientDir, configDir, binDir} {
		if err := os.MkdirAll(d, 0o755); err != nil {
			t.Fatal(err)
		}
	}
	for _, name := range []string{"DNF.exe", "glauncher_sdk.dll"} {
		if err := os.WriteFile(filepath.Join(clientDir, name), []byte("fixture"), 0o644); err != nil {
			t.Fatal(err)
		}
	}
	if err := os.WriteFile(filepath.Join(configDir, "login-info.json"), []byte("{}"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(binDir, "launcher.exe"), []byte("fixture"), 0o644); err != nil {
		t.Fatal(err)
	}
	cfg := `{
  "schemaVersion": 1,
  "client": {
    "dir": "` + filepath.ToSlash(clientDir) + `",
    "exe": "DNF.exe",
    "args": ["-StartFromLauncher", "-host-ip=127.0.0.1", "-host-port=39400", "-server_type=3", "-cmd_option=99", "-channel_id=1"],
    "extraArgs": [],
    "env": {},
    "timeoutSeconds": 0,
    "killOnTimeout": false
  },
  "server": {"host":"127.0.0.1","channelPort":39400,"gamePort":39401,"channelPortBase":39501,"checkTcp":true,"probeTimeoutMs":1500},
  "channel": {"mode":"native-args","serverId":2,"channelId":33,"name":"Local Test","onlineType":22,"host":"127.0.0.1","port":40629},
  "account": {"name":"","rememberName":true},
  "render": {"mode":"d3d11"},
  "loginInfo": {"mode":"passthrough","jsonFile":"login-info.json","maxBytes":4096},
  "logging": {"eventsPath":"..\\launcher-events.jsonl"},
  "ui": {"errorDialog":true}
}`
	cfgPath = filepath.Join(configDir, "launcher.json")
	if err := os.WriteFile(cfgPath, []byte(cfg), 0o644); err != nil {
		t.Fatal(err)
	}
	return root, cfgPath
}

func TestLoadResolvesRelativePathsAndArgs(t *testing.T) {
	root, cfgPath := writeValidFixture(t)
	cfg, err := Load(cfgPath)
	if err != nil {
		t.Fatalf("Load: %v", err)
	}
	if cfg.ConfigPath != cfgPath {
		t.Fatalf("ConfigPath=%q want %q", cfg.ConfigPath, cfgPath)
	}
	if cfg.Client.Dir != filepath.Join(root, "client") {
		t.Fatalf("Client.Dir=%q", cfg.Client.Dir)
	}
	wantLogin := filepath.Join(root, "configs", "login-info.json")
	if cfg.LoginInfo.JSONFile != wantLogin {
		t.Fatalf("LoginInfo.JSONFile=%q want %q", cfg.LoginInfo.JSONFile, wantLogin)
	}
	wantEvents := filepath.Join(root, "launcher-events.jsonl")
	if cfg.Logging.EventsPath != wantEvents {
		t.Fatalf("Logging.EventsPath=%q want %q", cfg.Logging.EventsPath, wantEvents)
	}
	args := cfg.EffectiveArgs()
	if len(args) != 6 || args[0] != "-StartFromLauncher" || args[5] != "-channel_id=1" {
		t.Fatalf("EffectiveArgs=%v", args)
	}
	launchArgs, err := cfg.EffectiveArgsForMode(cfg.Render.Mode)
	if err != nil || len(launchArgs) != 7 || launchArgs[6] != "--d3d11=1" {
		t.Fatalf("EffectiveArgsForMode=%v err=%v", launchArgs, err)
	}
}

func TestDiscoverConfigPathFindsSiblingConfigs(t *testing.T) {
	root, cfgPath := writeValidFixture(t)
	exePath := filepath.Join(root, "bin", "launcher.exe")
	got, err := DiscoverConfigPath("", exePath)
	if err != nil {
		t.Fatalf("DiscoverConfigPath: %v", err)
	}
	if got != cfgPath {
		t.Fatalf("DiscoverConfigPath=%q want %q", got, cfgPath)
	}
	t.Setenv("DNF_LAUNCHER_CONFIG", cfgPath)
	got, err = DiscoverConfigPath("", filepath.Join(testutil.TempDir(t), "elsewhere", "x.exe"))
	if err != nil || got != cfgPath {
		t.Fatalf("env precedence got=%q err=%v", got, err)
	}
}

func TestLoadRejectsUnknownField(t *testing.T) {
	_, cfgPath := writeValidFixture(t)
	raw, _ := os.ReadFile(cfgPath)
	raw = []byte(strings.Replace(string(raw), `"schemaVersion": 1,`, `"schemaVersion": 1, "unexpected": 42,`, 1))
	if err := os.WriteFile(cfgPath, raw, 0o644); err != nil {
		t.Fatal(err)
	}
	if _, err := Load(cfgPath); err == nil || !strings.Contains(err.Error(), "unexpected") {
		t.Fatalf("expected unknown field error, got %v", err)
	}
}

func TestLoadRejectsNonLoopbackAndBadPorts(t *testing.T) {
	_, cfgPath := writeValidFixture(t)
	raw, _ := os.ReadFile(cfgPath)
	bad := strings.Replace(string(raw), `"host":"127.0.0.1","channelPort":39400`, `"host":"192.168.1.10","channelPort":39400`, 1)
	if err := os.WriteFile(cfgPath, []byte(bad), 0o644); err != nil {
		t.Fatal(err)
	}
	if _, err := Load(cfgPath); err == nil || !strings.Contains(err.Error(), "loopback") {
		t.Fatalf("expected loopback error, got %v", err)
	}
	// restore and break timeout/kill pair
	if err := os.WriteFile(cfgPath, raw, 0o644); err != nil {
		t.Fatal(err)
	}
	bad = strings.Replace(string(raw), `"timeoutSeconds": 0,`+"\n"+`    "killOnTimeout": false`, `"timeoutSeconds": 0,`+"\n"+`    "killOnTimeout": true`, 1)
	if err := os.WriteFile(cfgPath, []byte(bad), 0o644); err != nil {
		t.Fatal(err)
	}
	if _, err := Load(cfgPath); err == nil || !strings.Contains(err.Error(), "killOnTimeout") {
		t.Fatalf("expected killOnTimeout error, got %v", err)
	}
}

func TestLoadRejectsMissingExecutable(t *testing.T) {
	_, cfgPath := writeValidFixture(t)
	raw, err := os.ReadFile(cfgPath)
	if err != nil {
		t.Fatal(err)
	}
	bad := strings.Replace(string(raw), `"exe": "DNF.exe"`, `"exe": "Missing.exe"`, 1)
	if err := os.WriteFile(cfgPath, []byte(bad), 0o644); err != nil {
		t.Fatal(err)
	}
	if _, err := Load(cfgPath); err == nil || !strings.Contains(err.Error(), "Missing.exe") {
		t.Fatalf("expected missing executable error, got %v", err)
	}
}
