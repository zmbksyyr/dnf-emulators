package config

import (
	"os"
	"strings"
	"testing"
)

const validPrimaryForceBlock = `"primaryForce": {
    "enabled": true,
    "mode": "external-write",
    "expectedExeSize": 302080000,
    "expectedExeSha256": "229a74b833ca033111e4941c5d884a1b710b93733ddb7a8df77d6ca7cface1da",
    "flagRva": "0x1062dc35",
    "flagValue": 1,
    "ipRva": "0x1062dd20",
    "ipValue": "0x0100007f",
    "portRva": "0x1062dd24",
    "portValue": 40629,
    "retryIntervalMs": 200,
    "timeoutMs": 30000,
    "readBack": true
  },`

func writePrimaryForceFixture(t *testing.T, block string) string {
	t.Helper()
	_, cfgPath := writeValidFixture(t)
	raw, err := os.ReadFile(cfgPath)
	if err != nil {
		t.Fatal(err)
	}
	updated := strings.Replace(string(raw), `"account": {"name":"","rememberName":true},`, block+"\n  \"account\": {\"name\":\"\",\"rememberName\":true},", 1)
	if updated == string(raw) {
		t.Fatal("failed to inject primaryForce block into fixture")
	}
	if err := os.WriteFile(cfgPath, []byte(updated), 0o644); err != nil {
		t.Fatal(err)
	}
	return cfgPath
}

func TestLoadPrimaryForceValid(t *testing.T) {
	cfgPath := writePrimaryForceFixture(t, validPrimaryForceBlock)
	cfg, err := Load(cfgPath)
	if err != nil {
		t.Fatalf("Load: %v", err)
	}
	if !cfg.PrimaryForce.Enabled {
		t.Fatal("PrimaryForce.Enabled=false")
	}
	v, err := cfg.PrimaryForce.Values()
	if err != nil {
		t.Fatalf("Values: %v", err)
	}
	if v.FlagRVA != 0x1062dc35 || v.FlagValue != 1 {
		t.Fatalf("flag parsed wrong: %+v", v)
	}
	if v.IpRVA != 0x1062dd20 || v.IpValue != 0x0100007f {
		t.Fatalf("ip parsed wrong: %+v", v)
	}
	if v.PortRVA != 0x1062dd24 || v.PortValue != 40629 {
		t.Fatalf("port parsed wrong: %+v", v)
	}
	if v.RetryIntervalMs != 200 || v.TimeoutMs != 30000 || !v.ReadBack {
		t.Fatalf("timing parsed wrong: %+v", v)
	}
	if got := cfg.PrimaryForce.ExpectedExeSHA256Normalized(); got != "229a74b833ca033111e4941c5d884a1b710b93733ddb7a8df77d6ca7cface1da" {
		t.Fatalf("sha normalized=%q", got)
	}
}

func TestLoadPrimaryForceDisabledAllowsOmittedBlock(t *testing.T) {
	_, cfgPath := writeValidFixture(t)
	cfg, err := Load(cfgPath)
	if err != nil {
		t.Fatalf("Load without primaryForce: %v", err)
	}
	if cfg.PrimaryForce.Enabled {
		t.Fatal("PrimaryForce should default disabled")
	}
}

func TestLoadPrimaryForceRejectsInvalid(t *testing.T) {
	cases := []struct {
		name    string
		modify  func(string) string
		wantSub string
	}{
		{"wrong mode", func(s string) string { return strings.Replace(s, `"external-write"`, `"in-process"`, 1) }, "primaryForce.mode"},
		{"missing flag rva", func(s string) string { return strings.Replace(s, `"flagRva": "0x1062dc35"`, `"flagRva": ""`, 1) }, "flagRva"},
		{"bad ip value", func(s string) string {
			return strings.Replace(s, `"ipValue": "0x0100007f"`, `"ipValue": "0x1ffffffff"`, 1)
		}, "ipValue"},
		{"bad port", func(s string) string { return strings.Replace(s, `"portValue": 40629`, `"portValue": 70000`, 1) }, "portValue"},
		{"bad sha length", func(s string) string {
			return strings.Replace(s, `"expectedExeSha256": "229a74b833ca033111e4941c5d884a1b710b93733ddb7a8df77d6ca7cface1da"`, `"expectedExeSha256": "229a74b8"`, 1)
		}, "expectedExeSha256"},
		{"bad sha hex", func(s string) string {
			return strings.Replace(s, `"expectedExeSha256": "229a74b833ca033111e4941c5d884a1b710b93733ddb7a8df77d6ca7cface1da"`, `"expectedExeSha256": "zz9a74b833ca033111e4941c5d884a1b710b93733ddb7a8df77d6ca7cface1da"`, 1)
		}, "expectedExeSha256"},
		{"zero size", func(s string) string {
			return strings.Replace(s, `"expectedExeSize": 302080000`, `"expectedExeSize": 0`, 1)
		}, "expectedExeSize"},
		{"zero rva", func(s string) string { return strings.Replace(s, `"flagRva": "0x1062dc35"`, `"flagRva": "0x0"`, 1) }, "non-zero"},
		{"timeout smaller than retry", func(s string) string {
			return strings.Replace(s, `"timeoutMs": 30000`, `"timeoutMs": 100`, 1)
		}, "timeoutMs"},
		{"retry too small", func(s string) string {
			return strings.Replace(s, `"retryIntervalMs": 200`, `"retryIntervalMs": 1`, 1)
		}, "retryIntervalMs"},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			cfgPath := writePrimaryForceFixture(t, tc.modify(validPrimaryForceBlock))
			if _, err := Load(cfgPath); err == nil || !strings.Contains(err.Error(), tc.wantSub) {
				t.Fatalf("expected error containing %q, got %v", tc.wantSub, err)
			}
		})
	}
}
