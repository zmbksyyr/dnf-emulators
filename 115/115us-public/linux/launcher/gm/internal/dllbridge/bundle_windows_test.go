//go:build windows

package dllbridge

import (
	"dfolauncher/gm/internal/dllconfig"
	"dfolauncher/gm/internal/gmrules"
	"os"
	"path/filepath"
	"testing"
)

func testConfig(client string) dllconfig.Config {
	c := dllconfig.Config{Schema: 1, Enabled: true, Root: client, RulesPath: filepath.Join(client, "rules.json"), CatalogPath: filepath.Join(dllconfig.Dir(client), "catalog.json")}
	c.Stamp()
	return c
}

func TestInstallConflictLeavesOtherPatchUntouched(t *testing.T) {
	client := t.TempDir()
	p := filepath.Join(client, "dinput8.dll")
	if err := os.WriteFile(p, []byte("another mod"), 0600); err != nil {
		t.Fatal(err)
	}
	if err := Install(client, testConfig(client), gmrules.Catalog{}); err == nil {
		t.Fatal("unrelated proxy accepted")
	}
	b, _ := os.ReadFile(p)
	if string(b) != "another mod" {
		t.Fatal("unrelated proxy overwritten")
	}
	if _, err := os.Stat(dllconfig.ConfigPath(client)); !os.IsNotExist(err) {
		t.Fatal("partial config created on conflict")
	}
}

func TestInstallRepeatAndRemoveKeepsRules(t *testing.T) {
	client := t.TempDir()
	c := testConfig(client)
	if err := os.WriteFile(c.RulesPath, []byte("keep my rules"), 0600); err != nil {
		t.Fatal(err)
	}
	for i := 0; i < 2; i++ {
		if err := Install(client, c, gmrules.Catalog{Version: "test", Dungeons: []gmrules.CatalogDungeon{{ID: 3, MinLevel: 1, MinLevelKnown: true}}}); err != nil {
			t.Fatal(err)
		}
	}
	if yes, err := VerifyInstalled(client); err != nil || !yes {
		t.Fatalf("%v %v", yes, err)
	}
	var cat gmrules.Catalog
	if err := dllconfig.Read(c.CatalogPath, &cat); err != nil || len(cat.Dungeons) != 1 || !cat.Dungeons[0].MinLevelKnown {
		t.Fatalf("catalog: %+v %v", cat, err)
	}
	if err := Remove(client); err != nil {
		t.Fatal(err)
	}
	b, _ := os.ReadFile(c.RulesPath)
	if string(b) != "keep my rules" {
		t.Fatal("rules removed")
	}
	if yes, _ := VerifyInstalled(client); yes {
		t.Fatal("still installed")
	}
}

func TestRemoveChangedProxyDoesNotDeleteWorker(t *testing.T) {
	client := t.TempDir()
	if err := Install(client, testConfig(client), gmrules.Catalog{}); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(client, "dinput8.dll"), []byte("replacement"), 0600); err != nil {
		t.Fatal(err)
	}
	if err := Remove(client); err == nil {
		t.Fatal("modified proxy accepted")
	}
	if _, err := os.Stat(filepath.Join(dllconfig.Dir(client), dllconfig.DLLName)); err != nil {
		t.Fatal("worker partially deleted")
	}
}
