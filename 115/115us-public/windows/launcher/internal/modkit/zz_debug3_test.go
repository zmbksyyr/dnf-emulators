package modkit

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestZZDebugServerUninstall(t *testing.T) {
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
	dest := filepath.Join(module, ServerModsDir, "test.srv")
	if _, err := os.Stat(dest); err != nil {
		t.Fatalf("server 源码未落位：%v", err)
	}
	// 装完之后把 README 换成"人写的那份"（现场就是这样：协作者会在里面加整节）。
	// 卸载路径必须**一个字节都不改它** —— 从前的整份重写会在这里把它覆盖回模板。
	readme := filepath.Join(module, ServerModsDir, serverModsDocFile)
	human := "# 协作者维护的 mods 说明\n\n## 加载器 zz_mods_gen.go：怎么来的\n\n别覆盖我。\n"
	if err := os.WriteFile(readme, []byte(human), 0o644); err != nil {
		t.Fatal(err)
	}

	res, err := UninstallLayers(client, "test.srv", &UninstallOptions{Root: root})
	if err != nil {
		t.Fatalf("uninstall: %v", err)
	}
	for _, l := range res.Lines {
		t.Logf("line: %s", l)
	}
	if _, err := os.Stat(dest); !os.IsNotExist(err) {
		t.Fatalf("服务端源码目录应已删除：%v", err)
	}
	after, err := os.ReadFile(readme)
	if err != nil {
		t.Fatalf("卸载后 mods/%s 不该消失：%v", serverModsDocFile, err)
	}
	if string(after) != human {
		t.Fatalf("卸载改动了 mods/%s（标记区外的内容必须原样保留）：\n--- 现场 ---\n%s\n--- 之后 ---\n%s",
			serverModsDocFile, human, after)
	}
	gen, _ := os.ReadFile(filepath.Join(module, ServerModsDir, serverModsGenFile))
	if _, statErr := os.Stat(filepath.Join(module, "cmd", "wireprobe", serverModsGenFile)); statErr == nil {
		t.Fatalf("加载器不该再落在 cmd/wireprobe/ 下（已收口到 mods/）")
	}
	if !strings.Contains(string(gen), "func RegisterMods() {}") {
		t.Fatalf("卸载后加载器应回到干净形态：\n%s", gen)
	}
}
