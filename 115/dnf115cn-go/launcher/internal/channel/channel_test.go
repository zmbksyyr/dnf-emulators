package channel

import (
	"dnflocal-launcher/internal/testutil"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"dnflocal-launcher/internal/config"
)

func baseConfig() *config.Config {
	return &config.Config{
		Client: config.ClientConfig{
			Args: []string{"-StartFromLauncher", "-host-ip=127.0.0.1", "-host-port=39400", "-server_type=3", "-cmd_option=99", "-channel_id=1"},
		},
		Channel: config.ChannelConfig{
			Mode:       config.ChannelModeNativeArgs,
			ServerID:   2,
			ChannelID:  33,
			Name:       "Local Test",
			OnlineType: 22,
			Host:       "127.0.0.1",
			Port:       40629,
		},
	}
}

func TestPlanNativeArgsAndLoopbackGuard(t *testing.T) {
	cfg := baseConfig()
	route, err := Plan(cfg)
	if err != nil {
		t.Fatalf("Plan: %v", err)
	}
	if route.Mode != config.ChannelModeNativeArgs || route.ServerID != 2 || route.ChannelID != 33 || route.Port != 40629 {
		t.Fatalf("route=%+v", route)
	}

	cfg.Client.Args[1] = "-host-ip=10.0.0.5"
	if _, err := Plan(cfg); err == nil || !strings.Contains(err.Error(), "non-loopback") {
		t.Fatalf("expected loopback guard, got %v", err)
	}
}

func TestPlanServerDirectoryValidation(t *testing.T) {
	dir := testutil.TempDir(t)
	jsonPath := filepath.Join(dir, "channel-default-2-33.json")
	good := `{"server_id":2,"channel_id":33,"channel_name":"Local Test","online_type":22}`
	if err := os.WriteFile(jsonPath, []byte(good), 0o644); err != nil {
		t.Fatal(err)
	}
	cfg := baseConfig()
	cfg.Channel.Mode = config.ChannelModeServerDirectory
	cfg.Channel.DirectoryConfig = jsonPath
	route, err := Plan(cfg)
	if err != nil {
		t.Fatalf("Plan server-directory: %v", err)
	}
	if route.Mode != config.ChannelModeServerDirectory {
		t.Fatalf("mode=%s", route.Mode)
	}

	bad := `{"server_id":2,"channel_id":34,"channel_name":"Other","online_type":22}`
	if err := os.WriteFile(jsonPath, []byte(bad), 0o644); err != nil {
		t.Fatal(err)
	}
	if _, err := Plan(cfg); err == nil || !strings.Contains(err.Error(), "want server=2 channel=33") {
		t.Fatalf("expected mismatch error, got %v", err)
	}
}

func TestPlanClientConfigUnsupported(t *testing.T) {
	cfg := baseConfig()
	cfg.Channel.Mode = config.ChannelModeClientConfig
	if _, err := Plan(cfg); err == nil || !strings.Contains(err.Error(), "not implemented") {
		t.Fatalf("expected unsupported error, got %v", err)
	}
}
