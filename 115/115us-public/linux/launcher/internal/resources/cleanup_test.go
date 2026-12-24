// cleanup_test.go —— 「自动清理老旧资源」的必测场景（业主 2026-10-05 要求）。
//
// 核心是**边界**：清该清的（旧版本二进制/残留、旧会话目录、过期备份），
// 绝不碰不该碰的（玩家存档、设置、客户端目录、包根之外的任何东西）。
package resources

import (
	"os"
	"path/filepath"
	"testing"

	"dfolauncher/internal/logbus"
)

// ① 受管二进制的旧版本与残留被清掉，当前版本**不动**。
func TestCleanupRemovesStaleBinaries(t *testing.T) {
	root := t.TempDir()
	current := writeLocal(t, root, "server/work/dfo-lan/bin/wireprobe-pvf.exe", "MZ-current")
	stale := []string{
		"server/work/dfo-lan/bin/wireprobe-pvf.exe.previous-20261005-132900",
		"server/work/dfo-lan/bin/wireprobe-pvf.exe.old",
		"server/work/dfo-lan/bin/dfolauncher.exe.bak",
		"server/work/dfo_probe_tools/probe.exe.part",
		"server/work/dfo-lan/bin/wireprobe-dungeon26.exe.building",
	}
	for _, rel := range stale {
		writeLocal(t, root, rel, "old-bytes")
	}

	res := Cleanup(CleanupOptions{Root: root, Log: logbus.New(100)})
	if len(res.Removed) != len(stale) {
		t.Fatalf("应清掉 %d 个残留，实际 %d 个：%v", len(stale), len(res.Removed), res.Removed)
	}
	for _, rel := range stale {
		if _, err := os.Stat(filepath.Join(root, filepath.FromSlash(rel))); err == nil {
			t.Errorf("残留没被清掉：%s", rel)
		}
	}
	if _, err := os.Stat(current); err != nil {
		t.Errorf("当前版本不该被清：%v", err)
	}
	if res.Freed <= 0 {
		t.Error("应当统计释放字节数")
	}
}

// ② 旧会话目录：默认只留最近一次，其余清掉；超龄的一律清掉。
func TestCleanupKeepsNewestRunDir(t *testing.T) {
	root := t.TempDir()
	for _, name := range []string{
		"roles_persist_20261001_100000_000000_next37",
		"roles_persist_20261004_100000_000000_next37",
		"roles_persist_20261005_163640_985518_next37",
	} {
		writeLocal(t, root, filepath.ToSlash(filepath.Join("server/work/dfo-lan/runtime", name, "gateway.err")), "err")
	}
	// 存档与设置：绝不能被清。
	storage := writeLocal(t, root, "server/work/dfo-lan/runtime/storage/local.json", `{"driver":"sqlite"}`)
	settings := writeLocal(t, root, "launcher.settings.json", `{"selfupdate":{}}`)

	res := Cleanup(CleanupOptions{Root: root, Log: logbus.New(100)})
	if len(res.Removed) != 2 {
		t.Fatalf("应清掉 2 个旧会话目录，实际 %v", res.Removed)
	}
	newest := filepath.Join(root, "server", "work", "dfo-lan", "runtime", "roles_persist_20261005_163640_985518_next37")
	if _, err := os.Stat(newest); err != nil {
		t.Errorf("最近一次会话目录必须保留：%v", err)
	}
	for _, p := range []string{storage, settings} {
		if _, err := os.Stat(p); err != nil {
			t.Errorf("存档/设置不该被清：%v", err)
		}
	}
}

// ③ 资源备份只保留最近 N 份（默认 3）。
func TestCleanupKeepsRecentBackups(t *testing.T) {
	root := t.TempDir()
	stamps := []string{"20260930-100000", "20261001-100000", "20261002-100000", "20261003-100000", "20261004-100000"}
	for _, s := range stamps {
		writeLocal(t, root, filepath.ToSlash(filepath.Join("server/work/dfo-lan/runtime/resource-backup", s, "server", "work", "dfo-lan", "configs", "pvf-default.json")), "old")
	}
	res := Cleanup(CleanupOptions{Root: root, Log: logbus.New(100)})
	if len(res.Removed) != 2 {
		t.Fatalf("5 份备份应清掉 2 份（保留 3 份），实际 %v", res.Removed)
	}
	for _, keep := range stamps[2:] {
		p := filepath.Join(root, "server", "work", "dfo-lan", "runtime", "resource-backup", keep)
		if _, err := os.Stat(p); err != nil {
			t.Errorf("最近三份备份必须保留：%s（%v）", keep, err)
		}
	}
}

// ④ 绝不越界：客户端目录、日志、玩家自建文件、包根之外的文件一个都不能动。
func TestCleanupNeverLeavesPackRoot(t *testing.T) {
	root := t.TempDir()
	outside := t.TempDir()

	protected := map[string]string{
		"client/DFO.exe":                          "MZ",
		"client/DFO.exe.old":                      "MZ-outside-managed-dirs", // 客户端目录里的旧文件也不该动
		"logs/launcher.log":                       "log",
		"我的说明.txt":                                "player",
		"server/launcher.local.json":              `{"client_dir":"C:/DFO"}`,
		"server/work/dfo-lan/runtime/storage/dfolan.sqlite3": "DB",
	}
	for rel, body := range protected {
		writeLocal(t, root, rel, body)
	}
	outsideFile := filepath.Join(outside, "wireprobe-pvf.exe.old")
	if err := os.WriteFile(outsideFile, []byte("outside"), 0o644); err != nil {
		t.Fatal(err)
	}

	Cleanup(CleanupOptions{Root: root, Log: logbus.New(100)})

	for rel := range protected {
		if _, err := os.Stat(filepath.Join(root, filepath.FromSlash(rel))); err != nil {
			t.Errorf("不该被清：%s（%v）", rel, err)
		}
	}
	if _, err := os.Stat(outsideFile); err != nil {
		t.Errorf("包根之外的旧文件绝不能动：%v", err)
	}
}

// ⑥ 清理按"备份 / 残留的形态"判断（业主 2026-10-05 第二轮口径），不看本体是不是二进制；
// 而**形态上不像备份**的玩家文件一个字都不能动。
//
// 期望值**变了**（上一版收窄成"只清二进制派生的残留"）：`我的补丁.bak`、`掉落率.json.old`、
// `我的补丁~`、`说明.txt.part` 现在算残留、**会被删掉**。原因：收窄之后启动器自己的非二进制
// 残留（`*.pvfc.old`、`configs.json.bak`、`settings.json~`）再也没人清，磁盘越积越多；
// 而这些形态只由启动器在受管目录里产生。保护玩家的判据改成"形态"：玩家的
// `我的补丁.json`、`掉落率.json`、`我的说明.txt` 没有任何残留形态，永远不匹配。
func TestCleanupKeepsPlayerFilesButStillCleansOwnLeftovers(t *testing.T) {
	root := t.TempDir()

	player := []string{
		// 玩家自己写的补丁：没有残留形态 —— 一个字都不能动。
		"server/work/dfo-lan/runtime/我的补丁.json",
		"server/work/dfo-lan/runtime/掉落率.json",
		"server/work/dfo-lan/bin/我的说明.txt",
		"server/work/dfo_probe_tools/说明.txt",
		"server/runtime/我的配置.json",
		// configs/** 根本不在清理范围内：哪怕名字"像个备份"也不动。
		"server/work/dfo-lan/configs/我的补丁.json.bak",
		"server/work/dfo-lan/configs/pvf-drop-policy.json.old",
		// 形态不完整（没有"本体"）：孤立的 `.bak` / `~` 不算任何东西的备份。
		"server/work/dfo-lan/runtime/.bak",
		"server/work/dfo-lan/runtime/~",
	}
	for _, rel := range player {
		writeLocal(t, root, rel, "玩家自己的东西")
	}

	own := []string{ // 启动器/更新器自己的备份、残留：按形态照旧清掉
		"server/work/dfo-lan/bin/wireprobe-pvf.exe.previous-20261005-132900",
		"server/work/dfo-lan/bin/wireprobe-pvf.exe.old",
		"server/work/dfo-lan/bin/dfolauncher.exe.part",
		"server/work/dfo_probe_tools/probe.exe~",
		"server/work/dfo-lan/bin/115us-difficulty.dll.building",
		// 非二进制的派生缓存 / 半途备份：这一版重新纳入清理（就是收窄漏掉的那批）。
		"server/runtime/pvf-cache/dungeon26.pvfc.old",
		"server/work/dfo-lan/runtime/configs.json.bak",
		"server/work/dfo-lan/runtime/settings.json~",
		// 大小写不敏感：Windows 上 UPDATE.EXE.OLD 与 update.exe.old 是同一类残留。
		"server/work/dfo-lan/bin/UPDATE.EXE.OLD",
	}
	for _, rel := range own {
		writeLocal(t, root, rel, "old-bytes")
	}

	res := Cleanup(CleanupOptions{Root: root, Log: logbus.New(100)})
	// 反向对照：清掉的**恰好**是那批残留，一个都不多、一个都不少。
	// （比逐条 stat 更强：玩家文件只要出现在 Removed 里就会在这里露出来。）
	want := map[string]bool{}
	for _, rel := range own {
		want[rel] = true
	}
	if len(res.Removed) != len(want) {
		t.Fatalf("应清掉 %d 个残留，实际 %d 个：%v", len(want), len(res.Removed), res.Removed)
	}
	for _, rel := range res.Removed {
		if !want[rel] {
			t.Errorf("清掉了一个不该清的文件（玩家自己的东西）：%s", rel)
		}
	}
	for _, rel := range player {
		if _, err := os.Stat(filepath.Join(root, filepath.FromSlash(rel))); err != nil {
			t.Errorf("玩家的文件绝不能被清：%s（%v）", rel, err)
		}
	}
	for _, rel := range own {
		if _, err := os.Stat(filepath.Join(root, filepath.FromSlash(rel))); err == nil {
			t.Errorf("启动器自己的残留仍应清掉：%s", rel)
		}
	}
}

// ⑥c CleanBuildResidue（编译失败之后的自修复）只清"编译残骸"，**不碰回滚锚点**。
//
// 业主 2026-10-06：「针对编译失败增加删除错误文件的自我修复能力」。这条钉的正是它与日常
// 清理的分界 —— `*.previous-<时间戳>` 是上一版程序 = 玩家唯一的回滚锚点，编译失败时盘上那份
// 程序还在用，把它顺手清掉只会让玩家更没退路；而 `*.building` / `*.part` 那种半成品该清。
func TestCleanBuildResidueKeepsRollbackAnchor(t *testing.T) {
	root := t.TempDir()
	residue := []string{
		"server/work/dfo-lan/bin/wireprobe-pvf.exe.building",
		"server/work/dfo-lan/bin/dfolauncher.exe.part",
		"server/work/dfo_probe_tools/probe.exe.old",
		"server/work/dfo-lan/runtime/configs.json.bak",
		"server/work/dfo-lan/runtime/settings.json~",
	}
	for _, rel := range residue {
		writeLocal(t, root, rel, "half-written")
	}
	// 回滚锚点：日常清理会收敛它，**自修复绝不许动它**。
	anchor := "server/work/dfo-lan/bin/wireprobe-pvf.exe.previous-20261006-010101"
	writeLocal(t, root, anchor, "last-good-program")
	// 玩家自己的东西与当前程序：都不许动。
	keep := []string{
		"server/work/dfo-lan/bin/wireprobe-pvf.exe",
		"server/work/dfo-lan/runtime/我的补丁.json",
		"server/work/dfo-lan/configs/pvf-drop-policy.json.old", // 不在受管目录里，形态对也不动
	}
	for _, rel := range keep {
		writeLocal(t, root, rel, "keep-me")
	}

	res := CleanBuildResidue(root, logbus.New(100))
	if len(res.Removed) != len(residue) {
		t.Fatalf("应清掉 %d 个编译残骸，实际 %d 个：%v", len(residue), len(res.Removed), res.Removed)
	}
	for _, rel := range residue {
		if _, err := os.Stat(filepath.Join(root, filepath.FromSlash(rel))); err == nil {
			t.Errorf("编译残骸没被清掉：%s", rel)
		}
	}
	for _, rel := range append(keep, anchor) {
		if _, err := os.Stat(filepath.Join(root, filepath.FromSlash(rel))); err != nil {
			t.Errorf("自修复绝不该动这个文件：%s（%v）", rel, err)
		}
	}
	// 反向对照：日常 Cleanup 仍然收敛回滚锚点（两条路的分界就在这里，不能一起退化）。
	if !staleNameShape(filepath.Base(anchor), true) {
		t.Error("日常清理的判据仍然认 .previous- 形态")
	}
	if staleNameShape(filepath.Base(anchor), false) {
		t.Error("自修复的判据必须不认 .previous- 形态（那是回滚锚点）")
	}
}

// ⑥b staleName 的形态判据本身：凡是"备份 / 残留形态"才为真，玩家那种普通文件名必须为假。
//
// 单独钉一遍的原因是 ⑥ 只能证明"没删到那几个文件"，而这条红线要挡住的是**任意**玩家文件名；
// 判据写松一点点（例如把"前缀 .previous-"或"后缀 .txt"也算上）在 ⑥ 里可能看不出来。
func TestStaleNameShapes(t *testing.T) {
	junk := []string{
		"wireprobe-pvf.exe.old", "dfolauncher.exe.bak", "probe.exe.part", "115us-difficulty.dll.building",
		"dungeon26.pvfc.old", "configs.json.bak", "settings.json~", "UPDATE.EXE.OLD",
		"wireprobe-pvf.exe.previous-20261005-132900",
	}
	for _, name := range junk {
		if !staleName(name) {
			t.Errorf("这个形态是残留 / 备份，应被清理：%s", name)
		}
	}
	keep := []string{
		// 玩家自己写的文件（没有残留形态）。
		"我的补丁.json", "掉落率.json", "我的说明.txt", "pvf-drop-policy.json", "local.json",
		// 名字里带".previous-"/"~"但从没成形，或者只有"半截"后缀。
		".bak", "~", ".previous-", "说明.txt", "backup", "old",
	}
	for _, name := range keep {
		if staleName(name) {
			t.Errorf("这个文件不是残留 / 备份形态，绝不能被清理：%s", name)
		}
	}
}

// ⑤ 幂等：清完再清一次是零动作。
func TestCleanupIdempotent(t *testing.T) {
	root := t.TempDir()
	writeLocal(t, root, "server/work/dfo-lan/bin/dfolauncher.exe.old", "old")
	first := Cleanup(CleanupOptions{Root: root, Log: logbus.New(20)})
	if len(first.Removed) != 1 {
		t.Fatalf("第一次应清 1 个，实际 %v", first.Removed)
	}
	second := Cleanup(CleanupOptions{Root: root, Log: logbus.New(20)})
	if len(second.Removed) != 0 || second.Freed != 0 {
		t.Fatalf("第二次应零动作，实际 %+v", second)
	}
}
