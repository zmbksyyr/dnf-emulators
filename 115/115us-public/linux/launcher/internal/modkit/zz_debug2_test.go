package modkit

import (
	"encoding/json"
	"path/filepath"
	"testing"
)

func TestZZDebugServerRegistry(t *testing.T) {
	root := t.TempDir()
	module := filepath.Join(root, "server", "work", "dfo-lan")
	initServerModule(t, module)
	m := map[string]any{
		"schema": Schema2, "id": "test.srv", "version": "1", "name": "n",
		"permissions": []string{PermServerHook},
		"layers": map[string]any{"server": map[string]any{
			"package": ".", "hooks": []map[string]any{{"name": "server.boot"}},
		}},
	}
	// mod.go 必须声明 package modpkg：包名门禁见 support.go，表驱动用例在 layer2_test.go。
	zipPath := buildModZip(t, m, []pkgFile{{"server/mod.go", []byte("package modpkg\n\nfunc Register() {}\n")}})
	mm, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatal(err)
	}
	client := t.TempDir()
	if _, err := InstallLayers(client, mm, &LayerOptions{Root: root, SkipVerifyBuild: true}); err != nil {
		t.Fatalf("install: %v", err)
	}
	reg, err := LoadRegistry(client)
	if err != nil {
		t.Fatal(err)
	}
	b, _ := json.MarshalIndent(reg, "", "  ")
	t.Logf("registry after install:\n%s", b)
	for i := range reg.Mods {
		t.Logf("mod %s layers=%v entries=%d hasServerLayer=%v",
			reg.Mods[i].ID, reg.Mods[i].Layers, len(reg.Mods[i].Entries), hasServerLayer(&reg.Mods[i]))
		for _, e := range reg.Mods[i].Entries {
			t.Logf("   entry kind=%q target=%q", e.Kind, e.Target)
		}
	}
}
