package modkit

// rewardscripts_test.go —— server 层的 **Lua 奖励规则脚本**（<启动器根>/mods/*.lua）用例。
//
// 这一层与 Go 钩子最大的不同是"不参与编译"：只带脚本的 mod 装完**不需要** go build，
// 也不需要 Go 工具链。用例把这个差异钉住（否则将来有人把 applyServerLayer 改回
// "server 层一律走编译"，静默多出来的等待与工具链依赖没人会发现）。
//
// 另外几条边界也是实测会踩的（目录口径 2026-10-06 改为**启动器根的 mods/**，
// 与各个 mod 包同级平铺；卸载改为**不删脚本**）：
//   - 服务端是按平铺 *.lua 枚举脚本的，同名即冲突，跨 mod 必须拦在计划阶段；
//   - 现场已有同名脚本、内容不同（服主手放的）时**不许覆盖**；
//     但内容与包内一致时按"认领"放行（否则卸载过的 mod 永远装不回去）；
//   - 升级/安装失败回滚要把脚本撤干净（现场被改过则保留现场）；
//   - **用户卸载 mod 不删脚本**：文件留在盘上变成手工脚本，只摘注册表条目。

import (
	"bytes"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// newServerModuleRoot 造一个能被 serverModuleDirFor 认出的最小服务端模块。
//
// 它同时造出**宿主接线点**（`cmd/wireprobe/servermods.go`）：真实的 115 服务端源码树里
// 这个文件是存在的，所以"最小但真"的夹具也该有它 —— 否则 2026-10-07 新增的宿主门禁
// （modhost.go）会把每个 server 层用例都判成"这台服务端没有 mod 宿主"。
// 要专门验证门禁本身的用例请用 bareServerModuleRoot（只有 go.mod，没有宿主）。
func newServerModuleRoot(t *testing.T) (root, module string) {
	t.Helper()
	root, module = bareServerModuleRoot(t)
	writeHostSource(t, module)
	return root, module
}

// bareServerModuleRoot 造一个**没有 mod 宿主**的服务端模块（只有 go.mod）。
// 给宿主门禁用例当"宿主缺失"的现场。
func bareServerModuleRoot(t *testing.T) (root, module string) {
	t.Helper()
	root = t.TempDir()
	module = filepath.Join(root, "server", "work", "dfo-lan")
	if err := os.MkdirAll(module, 0o755); err != nil {
		t.Fatal(err)
	}
	writeModuleGoMod(t, module)
	return root, module
}

// writeModuleGoMod 在模块目录里写 go.mod（moduleModuleDir 的判据就靠它）。
func writeModuleGoMod(t *testing.T, module string) {
	t.Helper()
	if err := os.MkdirAll(module, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(module, "go.mod"),
		[]byte("module dfolan\n\ngo 1.26.0\n"), 0o644); err != nil {
		t.Fatal(err)
	}
}

// initServerModule 把某个目录初始化成"能被认出、并且有宿主"的服务端模块：
// go.mod + 宿主接线点。自定义造模块的用例调它，省得各写一遍还漏掉宿主。
func initServerModule(t *testing.T, module string) {
	t.Helper()
	writeModuleGoMod(t, module)
	writeHostSource(t, module)
}

// writeHostSource 在模块里造出宿主接线点（与真实服务端仓同名同位置，内容是占位注释）。
func writeHostSource(t *testing.T, module string) {
	t.Helper()
	p := filepath.Join(module, filepath.FromSlash(hostMainWiringFile))
	if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(p, []byte("package main\n\n// 夹具：宿主接线点（真实实现调 mods.RegisterMods()）。\n"), 0o644); err != nil {
		t.Fatal(err)
	}
}

// writeHostBinary 造一份"当前配置指向的服务端程序"的占位产物。
//
// withHost 决定这份产物里有没有宿主标记 —— 二进制侧判据是**字符串搜索**，所以夹具就写成
// 含/不含 `internal/servermod` 的字节，等价于"编译过宿主的程序 / 宿主出现之前那份旧程序"。
func writeHostBinary(t *testing.T, module string, withHost bool) string {
	t.Helper()
	p := filepath.Join(module, "bin", "wireprobe-pvf.exe")
	if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
		t.Fatal(err)
	}
	body := []byte("placeholder server binary\n")
	if withHost {
		body = append(body, []byte("dfolan/internal/servermod.(*Host).Register\n")...)
	}
	body = append(body, make([]byte, 4096)...) // 保证二进制侧不会被当成 0 字节半截文件
	if err := os.WriteFile(p, body, 0o644); err != nil {
		t.Fatal(err)
	}
	return p
}

// scriptManifest 造一份"只投放 Lua 规则脚本"的服务端层清单。
func scriptManifest(id, version string, scripts []string) map[string]any {
	return map[string]any{
		"schema": Schema2, "id": id, "version": version, "name": "规则脚本测试",
		"permissions": []string{PermServerScript},
		"layers": map[string]any{"server": map[string]any{
			"scripts": scripts,
		}},
	}
}

// loadScriptMod 打包并加载一份脚本 mod。
func loadScriptMod(t *testing.T, m map[string]any, files []pkgFile) *Manifest2 {
	t.Helper()
	zipPath := buildModZip(t, m, files)
	mm, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatalf("脚本 mod 加载失败：%v", err)
	}
	return mm
}

// TestRewardScriptOnlyModNeedsNoCompile：只带脚本的 mod 落位后不建 Go 包目录、
// 不写 import 清单、也不报告"要重新编译"。
func TestRewardScriptOnlyModNeedsNoCompile(t *testing.T) {
	root, module := newServerModuleRoot(t)
	client := t.TempDir()
	body := []byte("on(\"character_create\", function(ctx) end)\n")
	mm := loadScriptMod(t, scriptManifest("test.rules", "1", []string{"server/rules/hello.lua"}),
		[]pkgFile{{"server/rules/hello.lua", body}})

	res, err := InstallLayers(client, mm, &LayerOptions{Root: root})
	if err != nil {
		t.Fatalf("脚本 mod 安装失败：%v", err)
	}
	if res.Recompil {
		t.Error("只带脚本的 mod 不该报告需要重新编译服务端")
	}
	got, err := os.ReadFile(filepath.Join(root, ServerModsDir, "hello.lua"))
	if err != nil {
		t.Fatalf("脚本没落到 <启动器根>/%s/：%v", ServerModsDir, err)
	}
	if string(got) != string(body) {
		t.Fatalf("落位内容与包内不一致：%q", got)
	}
	if _, err := os.Stat(serverModDir(module, "test.rules")); err == nil {
		t.Error("只带脚本的 mod 不该在 mods/ 下建 Go 包目录")
	}
	gen := filepath.Join(module, ServerModsDir, serverModsGenFile)
	if b, err := os.ReadFile(gen); err == nil && strings.Contains(string(b), "test.rules") {
		t.Errorf("只带脚本的 mod 不该出现在 import 清单里：\n%s", b)
	}

	// 注册表里要有可还原的条目（卸载靠它）。
	rec := mustFindRecord(t, client, "test.rules")
	if rec == nil {
		t.Fatal("注册表里没有该 mod 的记录")
	}
	found := false
	for _, e := range rec.Entries {
		if e.Kind == KindServerScript && e.Target == "mods/hello.lua" {
			found = true
			if e.InstalledSHA256 != shaHex(body) {
				t.Errorf("登记的哈希与落位内容不符：%s", e.InstalledSHA256)
			}
		}
	}
	if !found {
		t.Fatalf("注册表里没有 server.script 条目：%+v", rec.Entries)
	}

	// 只读视图：归属应指向本 mod。
	items, _, err := ListRewardScripts(root, client)
	if err != nil {
		t.Fatal(err)
	}
	if len(items) != 1 || items[0].Name != "hello.lua" || items[0].Owner != "test.rules" {
		t.Fatalf("ListRewardScripts 结果不对：%+v", items)
	}
}

// TestRewardScriptsNeedServerScriptPermission：脚本动作要有 server.script 权限位。
func TestRewardScriptsNeedServerScriptPermission(t *testing.T) {
	body := []byte("-- x\n")
	m := scriptManifest("test.perm", "1", []string{"server/rules/x.lua"})
	m["permissions"] = []string{} // 故意漏声明
	zipPath := buildModZip(t, m, []pkgFile{{"server/rules/x.lua", body}})
	_, err := LoadPackage(zipPath, false)
	if err == nil {
		t.Fatal("漏声明 server.script 权限应被拒绝")
	}
	if !strings.Contains(err.Error(), PermServerScript) {
		t.Fatalf("报错应点名缺少的权限位，实际：%v", err)
	}
}

// TestRewardScriptPathRules：路径必须在 server/ 层下、必须是 .lua、同 mod 内同名要拦。
func TestRewardScriptPathRules(t *testing.T) {
	body := []byte("-- x\n")
	cases := []struct {
		name    string
		scripts []string
		files   []pkgFile
		want    string
	}{
		{
			name:    "不在 server 层下",
			scripts: []string{"client/rules/x.lua"},
			files:   []pkgFile{{"client/rules/x.lua", body}},
			want:    "必须写在 server 层目录下",
		},
		{
			name:    "不是 lua",
			scripts: []string{"server/rules/x.txt"},
			files:   []pkgFile{{"server/rules/x.txt", body}},
			want:    ".lua",
		},
		{
			name:    "同 mod 内落位重名",
			scripts: []string{"server/a/x.lua", "server/b/x.lua"},
			files:   []pkgFile{{"server/a/x.lua", body}, {"server/b/x.lua", body}},
			want:    "同名",
		},
		{
			name:    "上跳路径",
			scripts: []string{"server/../x.lua"},
			files:   []pkgFile{{"server/rules/x.lua", body}},
			want:    "路径非法",
		},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			zipPath := buildModZip(t, scriptManifest("test.bad", "1", tc.scripts), tc.files)
			_, err := LoadPackage(zipPath, false)
			if err == nil {
				t.Fatalf("应被拒绝（%s）", tc.name)
			}
			if !strings.Contains(err.Error(), tc.want) {
				t.Fatalf("报错应含 %q，实际：%v", tc.want, err)
			}
		})
	}
}

// TestRewardScriptPlanBlocksForeignOccupant：现场已有同名脚本、内容与包内不同且不属于
// 任何 mod 时，计划必须阻断（引擎绝不覆盖不认识的现场）。
func TestRewardScriptPlanBlocksForeignOccupant(t *testing.T) {
	root, _ := newServerModuleRoot(t)
	client := t.TempDir()
	dir := filepath.Join(root, ServerModsDir)
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	foreign := []byte("-- 服主自己放的\n")
	if err := os.WriteFile(filepath.Join(dir, "hello.lua"), foreign, 0o644); err != nil {
		t.Fatal(err)
	}
	mm := loadScriptMod(t, scriptManifest("test.rules", "1", []string{"server/rules/hello.lua"}),
		[]pkgFile{{"server/rules/hello.lua", []byte("-- mod 的\n")}})

	reg, _ := LoadRegistry(client)
	plan, err := BuildLayerPlanWithRoot(mm, client, reg, root)
	if err != nil {
		t.Fatal(err)
	}
	if !plan.Blocked() {
		t.Fatalf("同名脚本已被手工占用时应阻断：%+v", plan.Steps)
	}
	if _, err := InstallLayers(client, mm, &LayerOptions{Root: root}); err == nil {
		t.Fatal("被阻断的计划不该真的装上")
	}
	if b, _ := os.ReadFile(filepath.Join(dir, "hello.lua")); string(b) != string(foreign) {
		t.Fatalf("现场被覆盖了：%q", b)
	}
}

// TestRewardScriptSecondModSameNameBlocked：跨 mod 同名脚本要按注册表判冲突。
func TestRewardScriptSecondModSameNameBlocked(t *testing.T) {
	root, _ := newServerModuleRoot(t)
	client := t.TempDir()
	first := loadScriptMod(t, scriptManifest("mod.one", "1", []string{"server/rules/same.lua"}),
		[]pkgFile{{"server/rules/same.lua", []byte("-- one\n")}})
	if _, err := InstallLayers(client, first, &LayerOptions{Root: root}); err != nil {
		t.Fatal(err)
	}
	second := loadScriptMod(t, scriptManifest("mod.two", "1", []string{"server/rules/same.lua"}),
		[]pkgFile{{"server/rules/same.lua", []byte("-- two\n")}})
	reg, _ := LoadRegistry(client)
	plan, err := BuildLayerPlanWithRoot(second, client, reg, root)
	if err != nil {
		t.Fatal(err)
	}
	if !plan.Blocked() {
		t.Fatal("第二个 mod 声明同名脚本应被阻断（服务端是平铺加载，同名即冲突）")
	}
	if b, _ := os.ReadFile(filepath.Join(root, ServerModsDir, "same.lua")); string(b) != "-- one\n" {
		t.Fatalf("第一个 mod 的脚本被改动了：%q", b)
	}
}

// TestRewardScriptUninstallKeepsScriptOnDisk（2026-10-06 业主定调）：用户卸载 mod
// **不删脚本** —— 文件留在 <启动器根>/mods/ 里（内容一字不改）就地变成"手工脚本"，
// 注册表里的 server.script 条目要摘干净（否则管理器会一直说它"由 mod X 安装"）。
//
// 顺带钉住一件必须成立的事：卸载后**重新装同一个 mod 要能装回去** —— 现场那份
// "没主但内容一致"的同名文件必须被认领，而不是被"现场已有同名脚本"永远挡在门外。
func TestRewardScriptUninstallKeepsScriptOnDisk(t *testing.T) {
	root, _ := newServerModuleRoot(t)
	client := t.TempDir()
	body := []byte("-- 卸载后我要留在这儿\n")
	mm := loadScriptMod(t, scriptManifest("test.keep", "1", []string{"server/rules/keep.lua"}),
		[]pkgFile{{"server/rules/keep.lua", body}})
	if _, err := InstallLayers(client, mm, &LayerOptions{Root: root}); err != nil {
		t.Fatal(err)
	}
	full := filepath.Join(root, ServerModsDir, "keep.lua")
	if _, err := os.Stat(full); err != nil {
		t.Fatalf("前置条件不成立：脚本没落位（%v）", err)
	}

	res, err := UninstallLayers(client, "test.keep", &UninstallOptions{Root: root})
	if err != nil {
		t.Fatalf("卸载失败：%v", err)
	}
	if res.Skipped != 0 {
		t.Errorf("保留脚本是正常结局，不该计成「保留现场」：%+v", res)
	}
	got, err := os.ReadFile(full)
	if err != nil {
		t.Fatalf("卸载后脚本不该被删掉：%v", err)
	}
	if !bytes.Equal(got, body) {
		t.Fatalf("卸载不该改动脚本内容：%q", got)
	}
	// 日志里要明说"保留为手工脚本"，并指路「Lua 规则脚本」面板。
	if lines := strings.Join(res.Lines, "\n"); !strings.Contains(lines, "手工脚本") ||
		!strings.Contains(lines, "Lua 规则脚本") {
		t.Errorf("卸载输出里应说明脚本已保留为手工脚本并指路脚本面板：\n%s", lines)
	}
	// 注册表：这个 mod 的记录里不能再有 server.script 条目（记录本身也不该再留着）。
	if rec := mustFindRecord(t, client, "test.keep"); rec != nil {
		for _, e := range rec.Entries {
			if e.Kind == KindServerScript {
				t.Fatalf("卸载后注册表里还留着 server.script 条目：%+v", e)
			}
		}
	}
	// 只读视图：它现在是"手工脚本"（无归属）。
	items, _, err := ListRewardScripts(root, client)
	if err != nil {
		t.Fatal(err)
	}
	if len(items) != 1 || items[0].Name != "keep.lua" || items[0].Owner != "" {
		t.Fatalf("卸载后它应当作手工脚本列出（无归属）：%+v", items)
	}

	// 重新安装：现场内容与包内一致 ⇒ 计划按"认领"放行（StepSkip），不阻断。
	reg, _ := LoadRegistry(client)
	plan, err := BuildLayerPlanWithRoot(mm, client, reg, root)
	if err != nil {
		t.Fatal(err)
	}
	if plan.Blocked() {
		t.Fatalf("内容一致的同名现场不该阻断重装：%+v", plan.Steps)
	}
	claimed := false
	for _, s := range plan.Steps {
		if s.Kind == KindServerScript && s.Target == "mods/keep.lua" {
			if s.Status != StepSkip || !strings.Contains(s.Reason, "认领") {
				t.Fatalf("计划应说明「认领内容一致的现场」，实际：%+v", s)
			}
			claimed = true
		}
	}
	if !claimed {
		t.Fatalf("计划里没有脚本步骤：%+v", plan.Steps)
	}
	if _, err := InstallLayers(client, mm, &LayerOptions{Root: root}); err != nil {
		t.Fatalf("内容一致的现场应被认领（重新安装失败）：%v", err)
	}
	if got, _ := os.ReadFile(full); !bytes.Equal(got, body) {
		t.Fatalf("认领不该改动现场内容：%q", got)
	}
	if rec := mustFindRecord(t, client, "test.keep"); rec == nil || !hasRewardScripts(rec) {
		t.Fatalf("重新安装后注册表里应有 server.script 条目：%+v", rec)
	}
}

// TestRewardScriptUninstallKeepsModifiedFile：现场被改过的脚本同样是"保留" ——
// 卸载不删脚本这条与"现场改没改过"无关（业主原话：卸载 mod 不应该影响脚本）。
func TestRewardScriptUninstallKeepsModifiedFile(t *testing.T) {
	root, _ := newServerModuleRoot(t)
	client := t.TempDir()
	mm := loadScriptMod(t, scriptManifest("test.rules", "1", []string{"server/rules/mine.lua"}),
		[]pkgFile{{"server/rules/mine.lua", []byte("-- 原版\n")}})
	if _, err := InstallLayers(client, mm, &LayerOptions{Root: root}); err != nil {
		t.Fatal(err)
	}
	full := filepath.Join(root, ServerModsDir, "mine.lua")
	mine := []byte("-- 我改过的\n")
	if err := os.WriteFile(full, mine, 0o644); err != nil {
		t.Fatal(err)
	}
	res, err := UninstallLayers(client, "test.rules", &UninstallOptions{Root: root})
	if err != nil {
		t.Fatalf("卸载失败：%v", err)
	}
	if b, _ := os.ReadFile(full); string(b) != string(mine) {
		t.Fatalf("被改动的脚本不该被删/被覆盖：%q", b)
	}
	if lines := strings.Join(res.Lines, "\n"); !strings.Contains(lines, "手工脚本") {
		t.Errorf("卸载输出里应说明脚本已保留为手工脚本：\n%s", lines)
	}
}

// TestRewardScriptUpgradeReplacesAndRetires：升级时新脚本落位、不再声明的旧脚本退场
// （这是**内部回滚**语义：哈希一致才删 —— 与用户卸载不同）。
func TestRewardScriptUpgradeReplacesAndRetires(t *testing.T) {
	root, _ := newServerModuleRoot(t)
	client := t.TempDir()
	dir := filepath.Join(root, ServerModsDir)

	v1 := loadScriptMod(t, scriptManifest("test.rules", "1", []string{"server/rules/old.lua"}),
		[]pkgFile{{"server/rules/old.lua", []byte("-- old\n")}})
	if _, err := InstallLayers(client, v1, &LayerOptions{Root: root}); err != nil {
		t.Fatal(err)
	}

	v2 := loadScriptMod(t, scriptManifest("test.rules", "2", []string{"server/rules/new.lua"}),
		[]pkgFile{{"server/rules/new.lua", []byte("-- new\n")}})
	res, err := InstallLayers(client, v2, &LayerOptions{Root: root})
	if err != nil {
		t.Fatalf("升级失败：%v", err)
	}
	if _, err := os.Stat(filepath.Join(dir, "old.lua")); err == nil {
		t.Errorf("旧脚本没退场（升级后应只剩新脚本）：%v", res.Lines)
	}
	if b, err := os.ReadFile(filepath.Join(dir, "new.lua")); err != nil || string(b) != "-- new\n" {
		t.Fatalf("新脚本没落位：%v / %q", err, b)
	}
}

// TestRewardScriptUpgradeToHookOnlyRetiresScripts：新版本改成只带 Go 钩子时，
// 旧脚本也要退场（那时 applyServerLayer 只走 Go 包那一段）。
func TestRewardScriptUpgradeToHookOnlyRetiresScripts(t *testing.T) {
	root, _ := newServerModuleRoot(t)
	client := t.TempDir()
	dir := filepath.Join(root, ServerModsDir)

	v1 := loadScriptMod(t, scriptManifest("test.mix", "1", []string{"server/rules/legacy.lua"}),
		[]pkgFile{{"server/rules/legacy.lua", []byte("-- legacy\n")}})
	if _, err := InstallLayers(client, v1, &LayerOptions{Root: root}); err != nil {
		t.Fatal(err)
	}

	v2raw := map[string]any{
		"schema": Schema2, "id": "test.mix", "version": "2", "name": "规则脚本测试",
		"permissions": []string{PermServerHook},
		"layers": map[string]any{"server": map[string]any{
			"package": ".", "hooks": []map[string]any{{"name": "server.boot"}},
		}},
	}
	v2 := loadScriptMod(t, v2raw, []pkgFile{
		{"server/mod.go", []byte("package " + ModPackageName + "\n\nfunc Register() {}\n")},
	})
	if _, err := InstallLayers(client, v2, &LayerOptions{Root: root, SkipVerifyBuild: true}); err != nil {
		t.Fatalf("升级到 Go 钩子版失败：%v", err)
	}
	if _, err := os.Stat(filepath.Join(dir, "legacy.lua")); err == nil {
		t.Error("新版不再声明脚本，旧脚本应已退场")
	}
}

// TestRewardScriptUpgradeFromHookOnlyRetiresGoPackage：反方向 —— 新版本只留规则脚本、
// 不再声明 Go 钩子时，**上一版的 Go 包必须退场**。
//
// 为什么单钉一条：那时 applyServerGoPackage 根本不会被调用，源码目录没人处理，
// 而 mods/zz_mods_gen.go 仍会 import 它 —— 作者以为"这版只发规则了"，
// 实际旧钩子代码还在服务端里跑（"卸载了一半"）。
func TestRewardScriptUpgradeFromHookOnlyRetiresGoPackage(t *testing.T) {
	root, module := newServerModuleRoot(t)
	client := t.TempDir()

	v1raw := map[string]any{
		"schema": Schema2, "id": "test.mix2", "version": "1", "name": "混合测试",
		"permissions": []string{PermServerHook},
		"layers": map[string]any{"server": map[string]any{
			"package": ".", "hooks": []map[string]any{{"name": "server.boot"}},
		}},
	}
	v1 := loadScriptMod(t, v1raw, []pkgFile{
		{"server/mod.go", []byte("package " + ModPackageName + "\n\nfunc Register() {}\n")},
	})
	if _, err := InstallLayers(client, v1, &LayerOptions{Root: root, SkipVerifyBuild: true}); err != nil {
		t.Fatal(err)
	}
	gen := filepath.Join(module, ServerModsDir, serverModsGenFile)
	if b, err := os.ReadFile(gen); err != nil || !strings.Contains(string(b), "test.mix2") {
		t.Fatalf("第一版应写入加载器：%v / %s", err, b)
	}

	// 第二版：同一个 id，改成只带规则脚本（权限位换成 server.script）。
	v2 := loadScriptMod(t, scriptManifest("test.mix2", "2", []string{"server/rules/only.lua"}),
		[]pkgFile{{"server/rules/only.lua", []byte("-- only\n")}})
	reg, _ := LoadRegistry(client)
	plan, err := BuildLayerPlanWithRoot(v2, client, reg, root)
	if err != nil {
		t.Fatal(err)
	}
	if !planHasStep(plan, "server.package") {
		t.Errorf("计划里应写出「撤掉上一版 Go 包」这一步：%+v", plan.Steps)
	}
	res, err := InstallLayers(client, v2, &LayerOptions{Root: root})
	if err != nil {
		t.Fatalf("升级到只带脚本的版本失败：%v", err)
	}
	if _, err := os.Stat(serverModDir(module, "test.mix2")); err == nil {
		t.Errorf("上一版的 Go 包没退场（它仍会被加载器 import）：%v", res.Lines)
	}
	if b, err := os.ReadFile(gen); err == nil && strings.Contains(string(b), "test.mix2") {
		t.Errorf("加载器里还留着旧 import：\n%s", b)
	}
	if _, err := os.Stat(filepath.Join(root, ServerModsDir, "only.lua")); err != nil {
		t.Errorf("新脚本没落位：%v", err)
	}
}

// planHasStep 报告计划里有没有某个 kind 的步骤。
func planHasStep(p *LayerPlan, kind string) bool {
	for _, s := range p.Steps {
		if s.Kind == kind {
			return true
		}
	}
	return false
}

// TestRewardScriptRollbackRemovesScripts：安装中途失败时（**内部回滚**语义），
// 脚本要跟着回滚 —— 哈希与登记一致 ⇒ 删掉。
func TestRewardScriptRollbackRemovesScripts(t *testing.T) {
	root, _ := newServerModuleRoot(t)
	client := t.TempDir()

	// 这一版同时带钩子（会走静态验证编译 ⇒ 失败）与脚本：失败后脚本必须不在盘上。
	raw := map[string]any{
		"schema": Schema2, "id": "test.rollback", "version": "1", "name": "回滚测试",
		"permissions": []string{PermServerHook, PermServerScript},
		"layers": map[string]any{"server": map[string]any{
			"scripts": []string{"server/rules/rb.lua"},
			"hooks":   []map[string]any{{"name": "server.boot"}},
		}},
	}
	mm := loadScriptMod(t, raw, []pkgFile{
		{"server/rules/rb.lua", []byte("-- rb\n")},
		{"server/mod.go", []byte("package " + ModPackageName + "\n\nfunc Register() { this is not go }\n")},
	})
	if _, err := InstallLayers(client, mm, &LayerOptions{Root: root}); err == nil {
		t.Fatal("Go 代码编不过时安装应失败")
	}
	if _, err := os.Stat(filepath.Join(root, ServerModsDir, "rb.lua")); err == nil {
		t.Error("安装失败后脚本应已回滚撤掉")
	}
	if rec := mustFindRecord(t, client, "test.rollback"); rec != nil && len(rec.Entries) > 0 {
		t.Errorf("回滚后不该留下落位条目：%+v", rec.Entries)
	}
}

// TestRewardScriptListReportsForeignFiles：手工放的脚本照列、归属为空、非 .lua 不列。
func TestRewardScriptListReportsForeignFiles(t *testing.T) {
	root, _ := newServerModuleRoot(t)
	dir := filepath.Join(root, ServerModsDir)
	if err := os.MkdirAll(filepath.Join(dir, "sub"), 0o755); err != nil {
		t.Fatal(err)
	}
	for _, n := range []string{"hand.lua", "note.txt"} {
		if err := os.WriteFile(filepath.Join(dir, n), []byte("-- x\n"), 0o644); err != nil {
			t.Fatal(err)
		}
	}
	items, note, err := ListRewardScripts(root, "")
	if err != nil {
		t.Fatal(err)
	}
	if len(items) != 1 || items[0].Name != "hand.lua" {
		t.Fatalf("只该列出平铺 .lua：%+v", items)
	}
	if items[0].Owner != "" {
		t.Errorf("手工放的脚本不该有归属：%+v", items[0])
	}
	if !strings.Contains(note, "客户端") {
		t.Errorf("没配客户端目录时应给出归属不可判定的说明，实际：%q", note)
	}
}

// TestRewardScriptProvidersExcludeSelf：mod 自己落的脚本不该被标成"被它自己盖住"。
//
// 带 hooks 的 mod 会把 mod.json 落进 mods/<id>/，于是它自己也出现在"谁带同名脚本"里；
// 页面若照抄那份列表，就会对同一份文件同时说"由 mod X 安装"和"会盖住 mod X"。
func TestRewardScriptProvidersExcludeSelf(t *testing.T) {
	root, _ := newServerModuleRoot(t)
	client := t.TempDir()
	raw := map[string]any{
		"schema": Schema2, "id": "test.self", "version": "1", "name": "自带脚本的 mod",
		"permissions": []string{PermServerHook, PermServerScript},
		"layers": map[string]any{"server": map[string]any{
			"scripts": []string{"server/rules/own.lua"},
			"hooks":   []map[string]any{{"name": "server.boot"}},
		}},
	}
	mm := loadScriptMod(t, raw, []pkgFile{
		{"server/rules/own.lua", []byte("-- own\n")},
		{"server/mod.go", []byte("package " + ModPackageName + "\n\nfunc Register() {}\n")},
	})
	if _, err := InstallLayers(client, mm, &LayerOptions{Root: root, SkipVerifyBuild: true}); err != nil {
		t.Fatal(err)
	}
	items, _, err := ListRewardScripts(root, client)
	if err != nil {
		t.Fatal(err)
	}
	if len(items) != 1 || items[0].Owner != "test.self" {
		t.Fatalf("归属不对：%+v", items)
	}
	if len(items[0].ProvidedBy) != 0 {
		t.Errorf("mod 自己的脚本不该算成被它自己盖住：%+v", items[0].ProvidedBy)
	}
}

// TestRewardScriptsDirAndEnvPinLauncherRoot：目录口径与"注入给服务端的环境变量"都钉在
// **启动器根**上（2026-10-06 业主定调）：脚本与各个 mod 包目录同级平铺，没有 scripts 子目录；
// 环境变量名必须是服务端侧优先级最高的那个 DFO_REWARD_SCRIPTS_DIR，值是本机真实路径。
func TestRewardScriptsDirAndEnvPinLauncherRoot(t *testing.T) {
	root := filepath.Join("pack-root")
	if ServerModsDir != "mods" {
		t.Fatalf("服务端 mod 目录名变了（%q）：脚本目录口径要跟着复核", ServerModsDir)
	}
	if got, want := RewardScriptsDir(root), filepath.Join(root, "mods"); got != want {
		t.Fatalf("脚本目录应是 <启动器根>/mods：%q ≠ %q", got, want)
	}
	if got, want := RewardScriptRelTarget("x.lua"), "mods/x.lua"; got != want {
		t.Fatalf("注册表目标应是 mods/<名>（平铺，无 scripts 段）：%q ≠ %q", got, want)
	}
	env := RewardScriptsEnv(root)
	if want := EnvRewardScriptsDir + "=" + RewardScriptsDir(root); env != want {
		t.Fatalf("注入给服务端的环境变量不对：%q ≠ %q", env, want)
	}
	if EnvRewardScriptsDir != "DFO_REWARD_SCRIPTS_DIR" {
		t.Fatalf("环境变量名必须是服务端侧优先搜索的 DFO_REWARD_SCRIPTS_DIR，实际：%q", EnvRewardScriptsDir)
	}
}

// ---------------------------------------------------------------------------
// 小工具
// ---------------------------------------------------------------------------
func mustFindRecord(t *testing.T, client, id string) *ModRecord {
	t.Helper()
	reg, err := LoadRegistry(client)
	if err != nil {
		t.Fatal(err)
	}
	return reg.find(id)
}
