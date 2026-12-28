package modlib

// scripts_test.go —— 「MOD 工具」页里 Lua 规则脚本那一块的读写用例。
//
// 这一块的判据来自引擎（internal/modkit）：文件名合法性、归属（注册表条目）。
// 用例重点钉住三条真实会踩的边界：
//   - 由 mod 安装的脚本在本页**只读**（改/删都拒绝，指路卸载）；
//   - 保存要挡住"两个人同时编辑互相盖掉"（哈希对不上就拒绝）；
//   - 非法文件名（带目录 / 不是 .lua / 上跳）一律拒绝，不许写到脚本目录之外。
//
// 目录口径 2026-10-06 起是 **<启动器根>/mods**（与各个 mod 包同级平铺，不再有 scripts 子目录）。

import (
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"dfolauncher/internal/modkit"
)

// newScriptFixture 造一个"服务端模块 + 空脚本目录"的假整合包根。
func newScriptFixture(t *testing.T) (root, module, client string) {
	t.Helper()
	root = t.TempDir()
	module = filepath.Join(root, "server", "work", "dfo-lan")
	if err := os.MkdirAll(module, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(module, "go.mod"),
		[]byte("module dfolan\n\ngo 1.26.0\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	client = t.TempDir()
	return root, module, client
}

// writeOwnedScript 造一份"由 test.mod 安装落位"的脚本（同时写注册表条目）。
// root 是**启动器根**：脚本目标相对它解析（mods/<名>）。
func writeOwnedScript(t *testing.T, root, client, name, body string) {
	t.Helper()
	dir := modkit.RewardScriptsDir(root)
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, name), []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	reg := map[string]any{
		"schema": 1,
		"mods": []map[string]any{{
			"id": "test.mod", "name": "测试", "version": "1", "schema": 2,
			"entries": []map[string]any{{
				"kind":            "server.script",
				"target":          "mods/" + name,
				"installedSHA256": shaOf(body),
			}},
		}},
	}
	raw, err := json.MarshalIndent(reg, "", "  ")
	if err != nil {
		t.Fatal(err)
	}
	stateDir := modkit.StateRoot(client)
	if err := os.MkdirAll(stateDir, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(stateDir, "registry.json"), raw, 0o644); err != nil {
		t.Fatal(err)
	}
}

func shaOf(body string) string {
	sum := sha256.Sum256([]byte(body))
	return hex.EncodeToString(sum[:])
}

// TestScriptStoreRequiresServerModule：找不到服务端模块时明确报错（不猜路径）。
func TestScriptStoreRequiresServerModule(t *testing.T) {
	if _, err := NewScriptStore(t.TempDir(), t.TempDir()); err == nil {
		t.Fatal("没有服务端模块时应报错")
	}
}

// TestScriptEnsureDirCreatesMissingDir：脚本目录不存在时「打开脚本目录」要能把它建出来。
//
// 2026-10-06 现场：界面那颗按钮点了无事发生 —— 目录在"还没装过带脚本的 mod、也没在这一页
// 存过脚本"时并不存在，通用「打开指定目录」按"目录不存在"拒绝，而前端当时是安静调用。
// 判据钉在数据层：EnsureDir 之后目录必须真的在盘上，且路径与 Save/List 用的是同一个。
func TestScriptEnsureDirCreatesMissingDir(t *testing.T) {
	root, _, client := newScriptFixture(t)
	s, err := NewScriptStore(root, client)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := os.Stat(s.ScriptsDir); !os.IsNotExist(err) {
		t.Fatalf("前置条件不成立：这个假整合包一开始不该有脚本目录（stat err=%v）", err)
	}

	dir, err := s.EnsureDir()
	if err != nil {
		t.Fatalf("建脚本目录失败：%v", err)
	}
	if dir != s.ScriptsDir {
		t.Fatalf("返回的目录与读写层用的不是同一个：%q ≠ %q", dir, s.ScriptsDir)
	}
	st, err := os.Stat(dir)
	if err != nil || !st.IsDir() {
		t.Fatalf("目录没建出来：%v", err)
	}
	// 必须是服务端真正读的那一处（<启动器根>/mods），而不是随便一个同名目录。
	if want := modkit.RewardScriptsDir(root); filepath.Clean(dir) != filepath.Clean(want) {
		t.Fatalf("建错地方了：%q ≠ %q", dir, want)
	}
	// 幂等：已经存在时再调一次不报错，也不改动任何东西。
	if again, err := s.EnsureDir(); err != nil || again != dir {
		t.Fatalf("重复调用应当是无操作：%q / %v", again, err)
	}
}

// TestScriptSaveListReadDelete：新建 → 列表 → 读回 → 删除 的完整一圈。
func TestScriptSaveListReadDelete(t *testing.T) {
	root, _, client := newScriptFixture(t)
	s, err := NewScriptStore(root, client)
	if err != nil {
		t.Fatal(err)
	}
	body := "-- hello\non(\"character_create\", function(ctx) end)\n"
	res, err := s.Save("newchar.lua", body, "")
	if err != nil {
		t.Fatalf("保存失败：%v", err)
	}
	if !res.Created {
		t.Error("第一次保存应报告新建")
	}
	if _, err := os.Stat(filepath.Join(s.ScriptsDir, "newchar.lua")); err != nil {
		t.Fatalf("文件没落盘：%v", err)
	}

	list, err := s.List()
	if err != nil {
		t.Fatal(err)
	}
	if list.Dir != s.ScriptsDir || len(list.Items) != 1 {
		t.Fatalf("列表不对：%+v", list)
	}
	if !strings.Contains(list.RestartHint, "重启服务端") {
		t.Errorf("每次都要给出「重启服务端」的提示，实际：%q", list.RestartHint)
	}
	item := list.Items[0]
	if item.Name != "newchar.lua" || item.ReadOnly || item.Owner != "" {
		t.Fatalf("手工脚本不该只读：%+v", item)
	}

	got, err := s.Read("newchar.lua")
	if err != nil || got != body {
		t.Fatalf("读回不一致：%v / %q", err, got)
	}

	// 内容变了：用旧哈希保存必须被拒（并发编辑保护）。
	if _, err := s.Save("newchar.lua", body+"-- 2\n", shaOf(body)); err != nil {
		t.Fatalf("哈希一致时应允许保存：%v", err)
	}
	if _, err := s.Save("newchar.lua", "-- 3\n", shaOf(body)); err == nil {
		t.Fatal("哈希已过期时应拒绝保存")
	}

	if err := s.Delete("newchar.lua"); err != nil {
		t.Fatalf("删除失败：%v", err)
	}
	if _, err := os.Stat(filepath.Join(s.ScriptsDir, "newchar.lua")); err == nil {
		t.Fatal("删除后文件还在")
	}
}

// TestScriptSaveRejectsBadNamesAndBody：非法文件名 / 空内容 / 超大内容都要拦。
func TestScriptSaveRejectsBadNamesAndBody(t *testing.T) {
	root, _, client := newScriptFixture(t)
	s, err := NewScriptStore(root, client)
	if err != nil {
		t.Fatal(err)
	}
	cases := []struct {
		name string
		body string
	}{
		{"sub/x.lua", "-- x\n"},     // 带目录：服务端按平铺枚举，读不到
		{"../escape.lua", "-- x\n"}, // 上跳
		{"x.txt", "-- x\n"},         // 不是 .lua
		{"x.lua", "   \n"},          // 空内容
		{"x.lua", strings.Repeat("a", modkit.MaxRewardScriptBytes+1)}, // 超大
	}
	for _, tc := range cases {
		if _, err := s.Save(tc.name, tc.body, ""); err == nil {
			t.Errorf("%q 应被拒绝", tc.name)
		}
	}
	if _, err := os.Stat(s.ScriptsDir); err == nil {
		t.Error("全部被拒时不该建出脚本目录")
	}
}

// TestScriptOwnedByModIsReadOnly：由 mod 安装的脚本在管理页只读（改/删都拒绝）。
func TestScriptOwnedByModIsReadOnly(t *testing.T) {
	root, _, client := newScriptFixture(t)
	writeOwnedScript(t, root, client, "modrule.lua", "-- mod 的\n")
	s, err := NewScriptStore(root, client)
	if err != nil {
		t.Fatal(err)
	}
	list, err := s.List()
	if err != nil {
		t.Fatal(err)
	}
	if len(list.Items) != 1 {
		t.Fatalf("列表项数不对：%+v", list.Items)
	}
	if list.Items[0].Owner != "test.mod" || !list.Items[0].ReadOnly {
		t.Fatalf("归属/只读标记不对：%+v", list.Items[0])
	}
	if _, err := s.Save("modrule.lua", "-- 我改的\n", list.Items[0].SHA256); err == nil {
		t.Error("不该允许改写 mod 安装的脚本")
	}
	if err := s.Delete("modrule.lua"); err == nil {
		t.Error("不该允许删除 mod 安装的脚本")
	}
	if b, _ := os.ReadFile(filepath.Join(s.ScriptsDir, "modrule.lua")); string(b) != "-- mod 的\n" {
		t.Fatalf("现场被改动了：%q", b)
	}
}

// TestScriptImportCopiesBasename：导入用源文件的基名，同名时不覆盖。
func TestScriptImportCopiesBasename(t *testing.T) {
	root, _, client := newScriptFixture(t)
	s, err := NewScriptStore(root, client)
	if err != nil {
		t.Fatal(err)
	}
	src := filepath.Join(t.TempDir(), "picked.lua")
	if err := os.WriteFile(src, []byte("-- picked\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	res, err := s.Import(src)
	if err != nil {
		t.Fatalf("导入失败：%v", err)
	}
	if res.Name != "picked.lua" || !res.Created {
		t.Fatalf("导入结果不对：%+v", res)
	}
	if _, err := s.Import(src); err == nil {
		t.Error("目标已存在时应拒绝（不覆盖）")
	}
}

// TestScriptListReportsProviders：某个已装 mod 自带同名脚本时，列表要给出"会盖住"的提示。
func TestScriptListReportsProviders(t *testing.T) {
	root, module, client := newScriptFixture(t)
	// 造一个"已装的 Go 包 mod"，它的 mod.json 声明了 server/scripts/same.lua。
	dir := filepath.Join(module, "mods", "test.hooked")
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	man := map[string]any{
		"schema": 2, "id": "test.hooked", "version": "1", "name": "带脚本的 mod",
		"permissions": []string{modkit.PermServerScript},
		"layers": map[string]any{"server": map[string]any{
			"scripts": []string{"server/scripts/same.lua"},
		}},
	}
	raw, _ := json.Marshal(man)
	if err := os.WriteFile(filepath.Join(dir, "mod.json"), raw, 0o644); err != nil {
		t.Fatal(err)
	}
	scriptsDir := modkit.RewardScriptsDir(root)
	if err := os.MkdirAll(scriptsDir, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(scriptsDir, "same.lua"), []byte("-- 我放的\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	s, err := NewScriptStore(root, client)
	if err != nil {
		t.Fatal(err)
	}
	list, err := s.List()
	if err != nil {
		t.Fatal(err)
	}
	if len(list.Items) != 1 || len(list.Items[0].ProvidedBy) != 1 ||
		list.Items[0].ProvidedBy[0] != "test.hooked" {
		t.Fatalf("没给出「会盖住某个 mod」的提示：%+v", list.Items)
	}
}
