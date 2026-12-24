package modkit

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// TestRollbackRemovesStagedServerLayer 钉住"安装失败后服务端层要撤干净"。
//
// 现场（2026-10-06 在页面里实测到）：装一个含 server 层的 mod 时，静态验证编译失败
// （那台机器上 go 建不了工作目录），安装按设计回滚了 —— 但 `mods/<id>/` 里已经有文件，
// 而回滚只删"空目录"，于是 `import "dfolan/mods/<id>"` 留在 zz_mods_gen.go 里：
// 下一次服务端构建直接编不过，操作者看到的却是"安装失败，已回滚"。
//
// 这里用一个**不依赖 Go 工具链**的确定性失败来复现那条路径：
// server 层先落位成功，随后 client 层的 exe.patch 因"现场字节不符"失败 → 触发回滚。
func TestRollbackRemovesStagedServerLayer(t *testing.T) {
	root := t.TempDir()
	module := filepath.Join(root, "server", "work", "dfo-lan")
	// initServerModule：go.mod + 宿主接线点。没有后者的话 2026-10-07 的宿主门禁会先一步
	// 拒绝安装，本用例要复现的"落位成功、后一步失败后的回滚"就到不了。
	initServerModule(t, module)
	client := t.TempDir()
	// 现场 EXE 的哈希与清单声明一致，但**字节内容**与补丁的 before 不符
	// → 只有在真正施工时才会失败（这正是"计划管不到、回滚必须兜住"的那类失败；
	// 2026-10-06「去除 hash 校验」之后，逐处 before 字节校验就是唯一那条会拦下补丁的判据）。
	exe := make([]byte, 64)
	for i := range exe {
		exe[i] = 0xCC
	}
	if err := os.WriteFile(filepath.Join(client, "DFO.exe"), exe, 0o644); err != nil {
		t.Fatal(err)
	}
	m := map[string]any{
		"schema": Schema2, "id": "rollback.srv", "version": "1", "name": "n",
		"permissions": []string{PermServerHook, PermExePatch},
		"layers": map[string]any{
			"server": map[string]any{
				"package": ".", "hooks": []map[string]any{{"name": "server.boot"}},
			},
			"client": map[string]any{"ops": []map[string]any{{
				"kind": KindExePatch, "target": "DFO.exe",
				"sourceSHA256": shaHex(exe),
				"patches":      []map[string]any{{"offset": 0, "before": "aa", "after": "bb"}},
			}}},
		},
	}
	zipPath := buildModZip(t, m, []pkgFile{
		{"server/mod.go", []byte("package " + ModPackageName + "\n\nfunc Register() {}\n")},
		{"client/note.txt", []byte("声明了 client 层就得有 client/ 目录\n")},
	})
	mm, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatal(err)
	}
	// SkipVerifyBuild：本用例要复现的是"装到一半失败后的回滚"，不是编译本身；
	// 这样也不必依赖本机 Go 工具链，用例在任何机器上结果一致。
	_, err = InstallLayers(client, mm, &LayerOptions{Root: root, SkipVerifyBuild: true})
	if err == nil {
		t.Fatal("补丁现场字节不符时应当安装失败")
	}

	dir := filepath.Join(module, ServerModsDir, "rollback.srv")
	if _, statErr := os.Stat(dir); !os.IsNotExist(statErr) {
		t.Fatalf("回滚后服务端源码目录仍在：%s", dir)
	}
	gen, readErr := os.ReadFile(filepath.Join(module, ServerModsDir, serverModsGenFile))
	if readErr != nil {
		t.Fatalf("import 清单读不到：%v", readErr)
	}
	if strings.Contains(string(gen), "rollback.srv") {
		t.Fatalf("回滚后 import 清单里仍留着悬空 import（下次服务端构建会编不过）：\n%s", gen)
	}
	if !strings.Contains(string(gen), "func RegisterMods() {}") {
		t.Fatalf("没有 mod 时清单应当是合法的空实现：\n%s", gen)
	}
	// 被补丁改坏的 EXE 也必须原样（回滚不许留下半截现场）。
	after, _ := os.ReadFile(filepath.Join(client, "DFO.exe"))
	if after[0] != 0xCC {
		t.Fatalf("失败的回滚不该改动 EXE：%x", after[0])
	}
}
