package modlib

// deps_test.go —— 钉住"批量安装 / 批量卸载的顺序"与"只有服务端痕迹那类残留"。
//
// 两条反馈出自同一枚硬币的正反面：
//   - "mod 较多同时安装会报错" —— 引擎的依赖门禁要求 requires 里的 mod 已在注册表里，
//     而批量安装原先是**按勾选顺序**逐个喂下去的，{A(依赖 B), B} 这种最常见的一对
//     必然先在 A 上炸；
//   - "卸不掉 / 没装过却显示已安装" —— 安装状态有两路来源（注册表、服务端源码目录），
//     卸载凭据却只有注册表一份，两者不一致就卡成死循环。
//
// 这里的用例一律跑**真安装 / 真卸载**（不是只调 orchestrator 里那个排序函数）：
// 排序对了没用，引擎那道门禁认不认、注册表那 Unique 记录认不认，才是判据。

import (
	"crypto/sha256"
	"encoding/hex"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// ------------------------------------------------------------------ 夹具

// depPayload 让每个 mod 写不同的目标文件：file.add 的语义是"新增不允许覆盖"，
// 两个 mod 指向同一个 target 会先撞 make/冲突，测不到依赖顺序那件事本身。
type depFixture struct {
	lib    string
	client string
	root   string
}

func newDepFixture(t *testing.T) depFixture {
	t.Helper()
	root := t.TempDir()
	f := depFixture{
		lib:    filepath.Join(root, "mods"),
		client: filepath.Join(root, "client"),
		root:   root,
	}
	if err := os.MkdirAll(f.lib, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.MkdirAll(f.client, 0o755); err != nil {
		t.Fatal(err)
	}
	// 空注册表：布局到位但一条记录都没有 —— 否则 LoadRegistry 直接报错，
	// 安装状态会退化成"未装"，Trace 那条路径就测不到。
	writeRegistry(t, f.client, []map[string]any{})
	return f
}

func (f depFixture) store(t *testing.T) *Store {
	t.Helper()
	s, err := New(f.lib, f.client, f.root)
	if err != nil {
		t.Fatal(err)
	}
	return s
}

// depManifest 造一份"只带 client 层 file.add"的清单（不要 server 层 ——
// 那会要求 Go 工具链与服务端模块，把用例的重点带偏）。target 传 mods/%s.txt 之类的
// 相对路径：file.add 是"新增"，各 mod 互不冲突。
func depManifest(t *testing.T, id, name string, requires []string, target string, payload []byte) []byte {
	t.Helper()
	sum := sha256.Sum256(payload)
	man := map[string]any{
		"schema":      2,
		"id":          id,
		"version":     "1.0.0",
		"name":        name,
		"author":      "modkit 用例",
		"permissions": []string{"client.file.write"},
		"layers": map[string]any{"client": map[string]any{"ops": []any{map[string]any{
			"kind":   "file.add",
			"target": target,
			"source": "client/payload.txt",
			"size":   len(payload),
			"sha256": hex.EncodeToString(sum[:]),
		}}}},
	}
	if len(requires) > 0 {
		man["requires"] = requires
	}
	return mustJSON(man)
}

// putMod 在库里落一个 mod 目录（dirName 允许与 id 不同，方便造"同 id 两份"的场景）。
func (f depFixture) putMod(t *testing.T, dirName string, manifest []byte, payload []byte) {
	t.Helper()
	dir := filepath.Join(f.lib, filepath.FromSlash(dirName))
	if err := os.MkdirAll(filepath.Join(dir, "client"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, "client", "payload.txt"), payload, 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, ManifestName), manifest, 0o644); err != nil {
		t.Fatal(err)
	}
}

// ------------------------------------------------------------------ ① 安装顺序

// TestInstallOrdersDependenciesBeforeDependents：勾选顺序是"依赖者在后"，
// 结算时必须先装依赖 —— 这是本次修复的核心。
func TestInstallOrdersDependenciesBeforeDependents(t *testing.T) {
	f := newDepFixture(t)
	f.putMod(t, "zeta.top", depManifest(t, "zeta.top", "依赖方", []string{"alpha.base"},
		"mods/zeta.txt", []byte("zeta\n")), []byte("zeta\n"))
	f.putMod(t, "alpha.base", depManifest(t, "alpha.base", "底座", nil,
		"mods/alpha.txt", []byte("alpha\n")), []byte("alpha\n"))

	s := f.store(t)
	// 故意按"依赖方在前"的勾选顺序喂进去：修好之前，第一条就会被引擎的依赖门禁挡回。
	res, err := s.Install([]string{"zeta.top", "alpha.base"}, OpOptions{Root: f.root})
	if err != nil {
		t.Fatalf("批量安装不该整体报错：%v", err)
	}
	if len(res.Failed) != 0 {
		t.Fatalf("依赖在同一批里就该自己排好顺序，不该失败：%+v", res.Steps)
	}
	if !equalKeys(res.Done, []string{"alpha.base", "zeta.top"}) {
		t.Fatalf("两个都该装上且底座在前，实际完成项 %v", res.Done)
	}
	if _, err := os.Stat(filepath.Join(f.client, "mods", "zeta.txt")); err != nil {
		t.Fatalf("依赖方没落位：%v", err)
	}
}

// TestInstallAutoBringsInUnpickedDependency：只勾了依赖方，它在库里的底座也该被带上。
func TestInstallAutoBringsInUnpickedDependency(t *testing.T) {
	f := newDepFixture(t)
	f.putMod(t, "zeta.top", depManifest(t, "zeta.top", "依赖方", []string{"alpha.base"},
		"mods/zeta.txt", []byte("zeta\n")), []byte("zeta\n"))
	f.putMod(t, "alpha.base", depManifest(t, "alpha.base", "底座", nil,
		"mods/alpha.txt", []byte("alpha\n")), []byte("alpha\n"))

	s := f.store(t)
	res, err := s.Install([]string{"zeta.top"}, OpOptions{Root: f.root})
	if err != nil {
		t.Fatalf("批量安装不该整体报错：%v", err)
	}
	if len(res.Failed) != 0 {
		t.Fatalf("库里有的依赖应当被自动带上，不该失败：%+v", res.Steps)
	}
	if !equalKeys(res.Done, []string{"alpha.base", "zeta.top"}) {
		t.Fatalf("应当把底座自动装上，实际完成项 %v", res.Done)
	}
	// 多装了东西必须在结论里说出来 —— 玩家有权知道自己为什么多了两个文件。
	joined := strings.Join(res.Notes, "\n")
	if !strings.Contains(joined, "alpha.base") {
		t.Fatalf("Notes 里该写明自动带了谁，实际 %v", res.Notes)
	}
}

// TestInstallReportsDependencyMissingFromLibrary：依赖既没装、库里也没有 ⇒
// 别去白白撞一次门禁，直接说清"要去把谁导入进来"。
func TestInstallReportsDependencyMissingFromLibrary(t *testing.T) {
	f := newDepFixture(t)
	f.putMod(t, "zeta.top", depManifest(t, "zeta.top", "依赖方", []string{"ghost.absent"},
		"mods/zeta.txt", []byte("zeta\n")), []byte("zeta\n"))

	s := f.store(t)
	res, err := s.Install([]string{"zeta.top"}, OpOptions{Root: f.root})
	if err != nil {
		t.Fatalf("批量安装不该整体报错：%v", err)
	}
	if len(res.Done) != 0 {
		t.Fatalf("依赖不在库里时就不该装上，实际完成项 %v", res.Done)
	}
	if len(res.Steps) != 1 || !res.Steps[0].Blocked {
		t.Fatalf("应当给出一条被阻断的步骤，实际 %+v", res.Steps)
	}
	if msg := res.Steps[0].Error; !strings.Contains(msg, "ghost.absent") {
		t.Fatalf("阻断信息里要点名缺的是谁，实际 %q", msg)
	}
}

// TestInstallRefusesDependencyCycle：两个 mod 互相声明 requires ⇒ 报成环，而不是
// 死循环或悄悄丢掉一个。
func TestInstallRefusesDependencyCycle(t *testing.T) {
	f := newDepFixture(t)
	f.putMod(t, "loop.left", depManifest(t, "loop.left", "左", []string{"loop.right"},
		"mods/left.txt", []byte("left\n")), []byte("left\n"))
	f.putMod(t, "loop.right", depManifest(t, "loop.right", "右", []string{"loop.left"},
		"mods/right.txt", []byte("right\n")), []byte("right\n"))

	s := f.store(t)
	res, err := s.Install([]string{"loop.left", "loop.right"}, OpOptions{Root: f.root})
	if err != nil {
		t.Fatalf("成环时也不该整体报错（逐条失败回报给界面）：%v", err)
	}
	if len(res.Done) != 0 {
		t.Fatalf("成环时没有一种顺序能同时满足两者，不该装上：%v", res.Done)
	}
	for _, step := range res.Steps {
		if !strings.Contains(step.Error, "依赖成环") {
			t.Fatalf("应当报依赖成环，实际 %+v", step)
		}
	}
}

// ------------------------------------------------------------------ ② 卸载顺序

// installedPair 装出"依赖方 + 底座"一对，返回已就绪的 Store。
func (f depFixture) installedPair(t *testing.T) *Store {
	t.Helper()
	f.putMod(t, "zeta.top", depManifest(t, "zeta.top", "依赖方", []string{"alpha.base"},
		"mods/zeta.txt", []byte("zeta\n")), []byte("zeta\n"))
	f.putMod(t, "alpha.base", depManifest(t, "alpha.base", "底座", nil,
		"mods/alpha.txt", []byte("alpha\n")), []byte("alpha\n"))
	s := f.store(t)
	res, err := s.Install([]string{"zeta.top", "alpha.base"}, OpOptions{Root: f.root})
	if err != nil || len(res.Failed) != 0 {
		t.Fatalf("前提不成立：这一对应当能装上（err=%v，结果=%+v）", err, res)
	}
	return s
}

// TestUninstallOrderDependentsFirst：卸载方向相反 —— 依赖别人的先退场。
// 按勾选原顺序（底座在前）去卸，引擎本会以「被 zeta.top 依赖」把底座挡回来。
func TestUninstallOrderDependentsFirst(t *testing.T) {
	f := newDepFixture(t)
	s := f.installedPair(t)

	res, err := s.Uninstall([]string{"alpha.base", "zeta.top"}, OpOptions{Root: f.root})
	if err != nil {
		t.Fatalf("批量卸载不该整体报错：%v", err)
	}
	if len(res.Failed) != 0 {
		t.Fatalf("依赖方在同一批里就该先退场，不该失败：%+v", res.Steps)
	}
	if !equalKeys(res.Done, []string{"zeta.top", "alpha.base"}) {
		t.Fatalf("应当依赖方先卸、底座后卸，实际完成项 %v", res.Done)
	}
	if _, err := os.Stat(filepath.Join(f.client, "mods", "alpha.txt")); !os.IsNotExist(err) {
		t.Fatalf("底座的文件该被按备份删掉：%v", err)
	}
}

// TestUninstallExplainsBlockingDependent：只勾了底座、把依赖它的那个留在盘上 ⇒
// 明确讲"是谁挡着、把谁一起勾上"，而不是丢一句引擎内部的话。
func TestUninstallExplainsBlockingDependent(t *testing.T) {
	f := newDepFixture(t)
	s := f.installedPair(t)

	res, err := s.Uninstall([]string{"alpha.base"}, OpOptions{Root: f.root})
	if err != nil {
		t.Fatalf("批量卸载不该整体报错：%v", err)
	}
	if len(res.Done) != 0 {
		t.Fatalf("还有别人依赖它时不该卸掉：%v", res.Done)
	}
	if len(res.Steps) != 1 || !res.Steps[0].Blocked {
		t.Fatalf("应当给出一条被阻断的步骤，实际 %+v", res.Steps)
	}
	if msg := res.Steps[0].Error; !strings.Contains(msg, "zeta.top") {
		t.Fatalf("阻断信息里要点名谁在依赖它，实际 %q", msg)
	}
}

// ------------------------------------------------------------------ ③ 残留（Trace）

// traceFixture 造"服务端源码在盘上、注册表里没记录"的现场。
// 这正是玩家说的"没安装过却成为已安装状态，还卸不掉"。
func traceFixture(t *testing.T, modID string) (depFixture, string) {
	t.Helper()
	f := newDepFixture(t)
	module := filepath.Join(f.root, "server", "work", "dfo-lan")
	if err := os.MkdirAll(module, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(module, "go.mod"),
		[]byte("module dfolan\n\ngo 1.21\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	src := filepath.Join(module, "mods", modID)
	if err := os.MkdirAll(src, 0o755); err != nil {
		t.Fatal(err)
	}
	// 来源标记 + 源码：ListInstalledMods 认这两样，于是"安装状态"会被点亮。
	if err := os.WriteFile(filepath.Join(src, ".modkit-owner"), []byte(modID+"\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(src, "mod.go"),
		[]byte("package mod_residue\n\nfunc Register() {}\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	// 库里放一份同名 mod（含 server 层），让列表里出现这一行。
	f.putMod(t, modID, serverHookManifestJSON(modID, "残留 mod"), nil)
	return f, src
}

// TestSourceOnlyModIsMarkedAsResidue：不把它当正常"已安装"，也不该说它"生效"。
func TestSourceOnlyModIsMarkedAsResidue(t *testing.T) {
	f, _ := traceFixture(t, "ghost.residue")
	s := f.store(t)

	list, _, err := s.List()
	if err != nil {
		t.Fatal(err)
	}
	var got Mod
	for _, m := range list {
		if m.ID == "ghost.residue" {
			got = m
		}
	}
	if got.ID == "" {
		t.Fatalf("列表里应当有这一行：%+v", list)
	}
	if !got.Trace {
		t.Fatalf("只有服务端源码、注册表没记录 ⇒ Trace 必须为真（否则界面会显示成已安装）：%+v", got)
	}
	if got.EffectiveState != "残留（无安装记录）" {
		t.Fatalf("不该假装它在生效，实际 %q / %+v", got.EffectiveState, got)
	}
	if !strings.Contains(got.InstalledNote, "注册表") {
		t.Fatalf("说明里要讲清楚差的是哪一份凭据，实际 %q", got.InstalledNote)
	}
}

// TestUninstallCleansResidueLeftover：点卸载要能把这份残留清掉 —— 这就是反馈里那句
// "无法卸载"的解药。没有备份凭据，客户端一个字节都别动。
func TestUninstallCleansResidueLeftover(t *testing.T) {
	f, src := traceFixture(t, "ghost.residue")
	s := f.store(t)

	res, err := s.Uninstall([]string{"ghost.residue"}, OpOptions{Root: f.root})
	if err != nil {
		t.Fatalf("清理残留不该整体报错：%v", err)
	}
	if len(res.Failed) != 0 {
		t.Fatalf("残留应当能清掉，实际 %+v", res.Steps)
	}
	if _, err := os.Stat(src); !os.IsNotExist(err) {
		t.Fatalf("服务端源码目录该被撤掉：%v", err)
	}
	// 清掉之后再刷列表：不该还显示成已装/残留。
	list, _, err := s.List()
	if err != nil {
		t.Fatal(err)
	}
	for _, m := range list {
		if m.ID == "ghost.residue" && (m.Installed || m.Trace) {
			t.Fatalf("清完之后不该还显示成已装/残留：%+v", m)
		}
	}
}

// TestUninstallNothingToDoReportsClearly：什么痕迹都没有时，给的是"未安装"而不是
// 一句让人以为是 bug 的内部错误。
func TestUninstallNothingToDoReportsClearly(t *testing.T) {
	f := newDepFixture(t)
	f.putMod(t, "never.installed", depManifest(t, "never.installed", "没装过", nil,
		"mods/never.txt", []byte("never\n")), []byte("never\n"))
	s := f.store(t)

	res, err := s.Uninstall([]string{"never.installed"}, OpOptions{Root: f.root})
	if err != nil {
		t.Fatalf("批量卸载不该整体报错：%v", err)
	}
	if len(res.Done) != 0 {
		t.Fatalf("没装过就不该算卸载成功：%v", res.Done)
	}
	if len(res.Steps) != 1 {
		t.Fatalf("应当有一条步骤，实际 %+v", res.Steps)
	}
	if msg := res.Steps[0].Error; !strings.Contains(msg, "未安装") {
		t.Fatalf("该告诉操作者它压根没装过，实际 %q", msg)
	}
	if res.Steps[0].Blocked {
		t.Fatalf("这不是被别的东西挡着，别让界面显示成那类失败：%+v", res.Steps[0])
	}
}

// ------------------------------------------------------------------ 小组件

// equalKeys 比两个键列表（顺序敏感）。
func equalKeys(got, want []string) bool {
	if len(got) != len(want) {
		return false
	}
	for i := range want {
		if got[i] != want[i] {
			return false
		}
	}
	return true
}
