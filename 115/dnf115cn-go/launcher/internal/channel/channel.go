package channel

import (
	"encoding/json"
	"fmt"
	"os"
	"strings"

	"dnflocal-launcher/internal/config"
)

type Route struct {
	Mode              string `json:"mode"`
	ServerID          int    `json:"server_id"`
	ChannelID         int    `json:"channel_id"`
	Name              string `json:"name"`
	OnlineType        int    `json:"online_type"`
	Host              string `json:"host"`
	Port              int    `json:"port"`
	DirectoryConfig   string `json:"directory_config,omitempty"`
	ExpectedLocalPort int    `json:"expected_local_port"`
	Notes             string `json:"notes"`
}

type directoryRecord struct {
	ServerID    int    `json:"server_id"`
	ChannelID   int    `json:"channel_id"`
	ChannelName string `json:"channel_name"`
	OnlineType  int    `json:"online_type"`
}

// Plan validates the configured default-channel delivery route (R1/R2/R3).
// R1 (native-args): the launcher only passes configured client args.
// R2 (server-directory): the server's directory fixture/config advertises the
// target channel; when directoryConfig is supplied it is checked read-only.
// R3 (client-config): reserved for a working-copy client config experiment.
func Plan(cfg *config.Config) (*Route, error) {
	route := &Route{
		Mode:              cfg.Channel.Mode,
		ServerID:          cfg.Channel.ServerID,
		ChannelID:         cfg.Channel.ChannelID,
		Name:              cfg.Channel.Name,
		OnlineType:        cfg.Channel.OnlineType,
		Host:              cfg.Channel.Host,
		Port:              cfg.Channel.Port,
		DirectoryConfig:   cfg.Channel.DirectoryConfig,
		ExpectedLocalPort: cfg.Channel.Port,
	}

	switch cfg.Channel.Mode {
	case config.ChannelModeNativeArgs:
		notes := "R1 native-args: client args are passed verbatim from config"
		if len(cfg.Client.Args) > 0 {
			for _, arg := range cfg.EffectiveArgs() {
				lower := strings.ToLower(arg)
				if strings.HasPrefix(lower, "-host-ip=") && !strings.HasPrefix(lower, "-host-ip=127.") {
					return nil, fmt.Errorf("native-args contains non-loopback -host-ip: %s", arg)
				}
			}
		}
		route.Notes = notes
	case config.ChannelModeServerDirectory:
		if strings.TrimSpace(cfg.Channel.DirectoryConfig) == "" {
			return nil, fmt.Errorf("channel.mode=server-directory requires channel.directoryConfig")
		}
		raw, err := os.ReadFile(cfg.Channel.DirectoryConfig)
		if err != nil {
			return nil, fmt.Errorf("read channel.directoryConfig %s: %w", cfg.Channel.DirectoryConfig, err)
		}
		var record directoryRecord
		if err := json.Unmarshal(raw, &record); err != nil {
			return nil, fmt.Errorf("parse channel.directoryConfig %s: %w", cfg.Channel.DirectoryConfig, err)
		}
		if record.ServerID != cfg.Channel.ServerID || record.ChannelID != cfg.Channel.ChannelID {
			return nil, fmt.Errorf("channel.directoryConfig advertises server=%d channel=%d, want server=%d channel=%d", record.ServerID, record.ChannelID, cfg.Channel.ServerID, cfg.Channel.ChannelID)
		}
		if record.OnlineType != cfg.Channel.OnlineType {
			return nil, fmt.Errorf("channel.directoryConfig online_type=%d, want %d", record.OnlineType, cfg.Channel.OnlineType)
		}
		route.Notes = "R2 server-directory: directory config matches target server/channel/online_type"
	case config.ChannelModeClientConfig:
		return nil, fmt.Errorf("R3 client-config route is not implemented in launcher v0; use a working-copy experiment first")
	default:
		return nil, fmt.Errorf("unknown channel.mode %q", cfg.Channel.Mode)
	}
	return route, nil
}
