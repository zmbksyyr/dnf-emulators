package main

import (
	"context"
	"os"
	"path/filepath"
	"testing"

	"dfolauncher/internal/clientlogin"
)

func TestDisplayPVFCache(t *testing.T) {
	path := filepath.Join(t.TempDir(), "Script.pvf")
	var c displayPVFCache
	n := 0
	read := func() string { n++; return "AB" }
	if c.compare(path, "ab", read) != nil {
		t.Fatal("missing file shown as mismatch")
	}
	for _, data := range []string{"first", "second"} {
		if err := os.WriteFile(path, []byte(data), 0600); err != nil {
			t.Fatal(err)
		}
		if c.compare(path, "", read) != nil || c.compare(path, "ab", read) != true || c.compare(path, "cd", read) != false {
			t.Fatal("wrong display state")
		}
	}
	if n != 2 {
		t.Fatal("cached file change or reuse", n)
	}
}

func TestLocalInfoPVF(t *testing.T) {
	dir := os.Getenv("DFO_TEST_ISOLATED_PLAYER")
	if dir == "" {
		t.Skip("requires isolated service")
	}
	svc, err := clientlogin.NewService(dir)
	if err != nil {
		t.Fatal(err)
	}
	if err := svc.PrepareStartup(filepath.Join(dir, "..", "工作台", "单机", "data", "DFO.exe")); err != nil {
		t.Fatal(err)
	}
	info, err := svc.FetchInfo(context.Background())
	if err != nil || info.Status != "online" {
		t.Fatal("local service unavailable", err)
	}
	get := handleInfo(svc, dir)
	for i := 0; i < 2; i++ {
		v, err := get(nil)
		if err != nil || v.(map[string]any)["pvfMatch"] != true {
			t.Fatal("version chip", err)
		}
	}
}
