package main

import (
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
)

func TestServerResourceCacheDoesNotRequireUserCache(t *testing.T) {
	t.Setenv("LOCALAPPDATA", "")
	t.Setenv("XDG_CACHE_HOME", "relative-cache")
	root := t.TempDir()
	p := paths{root: root, clientPVF: filepath.Join(root, "data", "Script.pvf")}
	base, err := gmResourceCacheBase(p)
	if err != nil {
		t.Fatal(err)
	}
	if want := filepath.Join(root, "runtime", "gm-resources"); base != want {
		t.Fatalf("cache = %q, want %q", base, want)
	}
	if p.resourceCache != "" {
		t.Fatal("server cache must not enable desktop optional localization")
	}
	if err := os.MkdirAll(base, 0700); err != nil {
		t.Fatal(err)
	}
	stage, err := os.MkdirTemp(base, "prepare-")
	if err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(stage, "probe.json"), []byte("{}"), 0600); err != nil {
		t.Fatal(err)
	}
	if runtime.GOOS == "windows" {
		p.clientPVF = strings.ToUpper(p.clientPVF)
		if got, err := gmResourceCacheBase(p); err != nil || got != base {
			t.Fatalf("Windows case variant cache = %q, %v", got, err)
		}
	}
}

func TestDesktopResourceCacheDoesNotRequireUserCache(t *testing.T) {
	t.Setenv("LOCALAPPDATA", "")
	t.Setenv("XDG_CACHE_HOME", "relative-cache")
	base := filepath.Join(t.TempDir(), "resource-cache")
	got, err := gmResourceCacheBase(paths{resourceCache: base})
	if err != nil || got != base {
		t.Fatalf("desktop cache = %q, %v; want %q", got, err, base)
	}
}

func TestLauncherResourceCacheRemainsUserScoped(t *testing.T) {
	cache := t.TempDir()
	t.Setenv("LOCALAPPDATA", cache)
	t.Setenv("XDG_CACHE_HOME", cache)
	root := t.TempDir()
	got, err := gmResourceCacheBase(paths{root: root, clientPVF: filepath.Join(root, "client", "Script.pvf")})
	if err != nil {
		t.Fatal(err)
	}
	userCache, err := os.UserCacheDir()
	if err != nil {
		t.Fatal(err)
	}
	if want := filepath.Join(userCache, "DFO-115US-Launcher", "gm-resources"); got != want {
		t.Fatalf("launcher cache = %q, want %q", got, want)
	}
}
