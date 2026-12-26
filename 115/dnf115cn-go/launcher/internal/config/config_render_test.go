package config

import (
	"os"
	"strings"
	"testing"
)

func TestRenderArgForMode(t *testing.T) {
	if got := RenderArgForMode("d3d11"); got != "--d3d11=1" {
		t.Fatalf("d3d11 arg=%q", got)
	}
	if got := RenderArgForMode("d3d9"); got != "--d3d9=1" {
		t.Fatalf("d3d9 arg=%q", got)
	}
}

func TestParseRenderMode(t *testing.T) {
	for _, tc := range []struct{ in, want string }{
		{"d3d11", "d3d11"},
		{" D3D9 ", "d3d9"},
		{"D3D11", "d3d11"},
	} {
		got, err := ParseRenderMode(tc.in)
		if err != nil || got != tc.want {
			t.Fatalf("ParseRenderMode(%q)=%q,%v want %q", tc.in, got, err, tc.want)
		}
	}
	for _, bad := range []string{"", "dx11", "d3d10", "--d3d11=1"} {
		if _, err := ParseRenderMode(bad); err == nil {
			t.Fatalf("ParseRenderMode(%q) should fail", bad)
		}
	}
}

func TestLoadRejectsUnknownRenderMode(t *testing.T) {
	_, cfgPath := writeValidFixture(t)
	raw, err := os.ReadFile(cfgPath)
	if err != nil {
		t.Fatal(err)
	}
	bad := strings.Replace(string(raw), `"render": {"mode":"d3d11"}`, `"render": {"mode":"dx11"}`, 1)
	if bad == string(raw) {
		t.Fatal("failed to replace render mode")
	}
	if err := os.WriteFile(cfgPath, []byte(bad), 0o644); err != nil {
		t.Fatal(err)
	}
	if _, err := Load(cfgPath); err == nil || !strings.Contains(err.Error(), "render.mode") {
		t.Fatalf("expected render.mode error, got %v", err)
	}
}

func TestEffectiveArgsForModeOverridesAndDeduplicates(t *testing.T) {
	_, cfgPath := writeValidFixture(t)
	raw, err := os.ReadFile(cfgPath)
	if err != nil {
		t.Fatal(err)
	}
	raw = []byte(strings.Replace(string(raw), `"extraArgs": [],`, `"extraArgs": ["--d3d9=1", "-extra"],`, 1))
	if err := os.WriteFile(cfgPath, raw, 0o644); err != nil {
		t.Fatal(err)
	}
	cfg, err := Load(cfgPath)
	if err != nil {
		t.Fatalf("Load: %v", err)
	}
	args, err := cfg.EffectiveArgsForMode("d3d9")
	if err != nil {
		t.Fatalf("EffectiveArgsForMode: %v", err)
	}
	renderCount := 0
	for _, a := range args {
		if a == "--d3d11=1" || a == "--d3d9=1" {
			renderCount++
		}
	}
	if renderCount != 1 || args[len(args)-1] != "--d3d9=1" {
		t.Fatalf("args=%v", args)
	}
	foundExtra := false
	for _, a := range args {
		if a == "-extra" {
			foundExtra = true
		}
	}
	if !foundExtra {
		t.Fatalf("extra args lost: %v", args)
	}
	args11, err := cfg.EffectiveArgsForMode("d3d11")
	if err != nil || args11[len(args11)-1] != "--d3d11=1" {
		t.Fatalf("d3d11 args=%v err=%v", args11, err)
	}
	if _, err := cfg.EffectiveArgsForMode("bad"); err == nil {
		t.Fatal("bad render mode should fail")
	}
}
