// repair_source_test.go —— 「配对修复」专用取回（RepairFromSource）的验收。
//
// 2026-10-06 业主现场（日志 01:54 / 02:02）：盘上的 configs/pvf-default.json 与服务端程序不是同一版，
// 会话编排程序加载它时直接 exit status 1（Unknown profile key or invalid value:
// DFO_ATTUNEMENT_QUANTITY_MULTIPLIER）。业主两条硬要求：「不要python」「其他玩家更新启动器后可以正常使用」
// —— 修这一对只能按发布源取回受管资源，所以这条路上有三件必须成立的事：
//
//	① 只动点名的那个包（另一半与所有别的东西逐字节不变）；
//	② 绕过版本 ID 闸门、也无视「自动替换过期资源」开关（这一对已经读不通，不是"探到有新版"）；
//	③ 换之前先备份，且**不写**受管资源账本（只核了一两个包的结论不许冒充"整套已核"）。
package resources

import (
	"context"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"dfolauncher/internal/logbus"
	"dfolauncher/internal/toolchain"
)

// namedOnlySyncer 把既有的 fakeSource 包一层：只把**点名**的包交回上层。
//
// 为什么必须这样：线上 Syncer（toolchain.RefreshPackagesTo）返回的是 selected —— 点名的包。
// 既有替身 src.sync 返回全部两个包，拿它测"只换一半"会连另一半的文件一起走到比对逻辑里去。
func namedOnlySyncer(t *testing.T, src *fakeSource, asked *[][]string) func(context.Context, string, string, []string, *logbus.Bus, func(string, int64, int64)) (toolchain.Outcome, []toolchain.Package, error) {
	t.Helper()
	return func(ctx context.Context, root, destRoot string, names []string, log *logbus.Bus,
		progress func(string, int64, int64)) (toolchain.Outcome, []toolchain.Package, error) {
		*asked = append(*asked, append([]string(nil), names...))
		out, pkgs, err := src.sync(ctx, root, destRoot, names, log, progress)
		if err != nil {
			return out, nil, err
		}
		want := map[string]bool{}
		for _, n := range names {
			want[n] = true
		}
		var selected []toolchain.Package
		for _, p := range pkgs {
			if want[p.Name] {
				selected = append(selected, p)
			}
		}
		return out, selected, nil
	}
}

// repairFixture 造出"盘上有一对不匹配的文件、发布源能给出权威版本"的现场。
//
//	盘上：configs/pvf-default.json 是玩家/别的工具改过的那一份（与发布版本不同），
//	      bin/wireprobe-pvf.exe 与发布版本**逐字节一致**（不该被碰）。
func repairFixture(t *testing.T, replace bool) (root string, src *fakeSource, asked *[][]string) {
	t.Helper()
	root = t.TempDir()
	src = newFakeSource()
	asked = &[][]string{}
	restore := StubForTest(
		func(context.Context, string) (string, error) { return src.manifestFingerprint(), nil },
		namedOnlySyncer(t, src, asked), replace)
	t.Cleanup(restore)
	t.Cleanup(func() { src.calls = 0 })

	// 先让盘上处于"与发布版本一致"的状态，并跑一次完整校验把账本种上（线上也是这样：账本由
	// 完整校验/Seed 记账，配对修复只读它、不写它），再只改坏配置那一份。
	for rel, body := range src.files {
		writeLocal(t, root, rel, body)
	}
	if _, err := Sync(context.Background(), root, root, logbus.New(20), Hooks{}, nil); err != nil {
		t.Fatalf("种账本用的完整校验失败：%v", err)
	}
	writeLocal(t, root, "server/work/dfo-lan/configs/pvf-default.json",
		`{"binary":"bin/wireprobe-pvf.exe","environment":{"DFO_ATTUNEMENT_QUANTITY_MULTIPLIER":"5"}}`)
	// 种账本那一轮也走过同一个替身：把取包记录清掉，用例里的断言只统计**配对修复**这一轮。
	*asked = nil
	src.calls = 0
	return root, src, asked
}

// TestRepairFromSourceTouchesOnlyTheNamedPackage：《配对修复只动点名的包》——
// 配置那一半被换成发布版本，程序那一半与所有别的文件逐字节不变。
func TestRepairFromSourceTouchesOnlyTheNamedPackage(t *testing.T) {
	root, _, asked := repairFixture(t, true)
	const configRel = "server/work/dfo-lan/configs/pvf-default.json"
	const programRel = "server/work/dfo-lan/bin/wireprobe-pvf.exe"

	oldConfig, err := os.ReadFile(filepath.Join(root, filepath.FromSlash(configRel)))
	if err != nil {
		t.Fatal(err)
	}
	beforeLedger := ledgerBytes(t, root)
	programBefore := snapTree(t, root)[programRel]

	rep, err := RepairFromSource(context.Background(), root, root, []string{"server-configs"},
		logbus.New(50), Hooks{}, nil)
	if err != nil {
		t.Fatalf("配对修复失败：%v", err)
	}

	// ① 只取回了点名的那个包。
	if len(*asked) != 1 || len((*asked)[0]) != 1 || (*asked)[0][0] != "server-configs" {
		t.Fatalf("应当只点名取回 server-configs，实际 %v", *asked)
	}
	// ② 配置被换成发布版本。
	got, err := os.ReadFile(filepath.Join(root, filepath.FromSlash(configRel)))
	if err != nil {
		t.Fatal(err)
	}
	if string(got) != "MZ" && string(got) == string(oldConfig) {
		t.Fatalf("配置没有被替换（还是玩家那一份）")
	}
	if string(got) != `{"binary":"bin/wireprobe-pvf.exe"}` {
		t.Fatalf("配置应当被换成发布版本，实际 %q", string(got))
	}
	if len(rep.Replaced) != 1 || rep.Replaced[0] != configRel {
		t.Fatalf("Replaced 应当只有配置那一份，实际 %v", rep.Replaced)
	}
	// ③ 程序那一半与别的文件一个字节都没动。
	after := snapTree(t, root)
	if after[programRel] != programBefore {
		t.Errorf("程序那一半不该被碰：%+v → %+v", programBefore, after[programRel])
	}
	// ④ 备份：文件名 = 本体 + 时间戳（StubForTest 固定 2026-10-05 16:00:00），内容与旧文件逐字节一致。
	if len(rep.Backups) != 1 {
		t.Fatalf("应当记下 1 份备份，实际 %+v", rep.Backups)
	}
	wantBackup := filepath.Join(root, "server", "work", "dfo-lan", "runtime", "config-backup",
		"pvf-default-20261005-160000.json")
	if rep.Backups[0].Path != wantBackup {
		t.Fatalf("备份路径应当是 %s，实际 %s", wantBackup, rep.Backups[0].Path)
	}
	backup, err := os.ReadFile(wantBackup)
	if err != nil {
		t.Fatalf("备份不存在：%v", err)
	}
	if string(backup) != string(oldConfig) {
		t.Fatalf("备份内容必须与旧文件逐字节一致：\n旧 %q\n备 %q", string(oldConfig), string(backup))
	}
	// ⑤ 账本一个字节都没动（只核了一两个包的结论不许冒充"整套已核"）。
	if ledgerBytes(t, root) != beforeLedger {
		t.Errorf("配对修复不许写受管资源账本（%s 被改了）", cacheRel)
	}
	if !strings.Contains(rep.Detail(), "过期替换 1 个") {
		t.Errorf("报告要如实说换了几个：%q", rep.Detail())
	}
}

// TestRepairFromSourceIgnoresTheAutoReplaceSwitch：配对修复**无视**「自动替换过期资源」开关 ——
// 那个开关管的是"发布方发了新版要不要自动应用"，而这里的事是"这一对已经读不通、玩家起不来"。
func TestRepairFromSourceIgnoresTheAutoReplaceSwitch(t *testing.T) {
	root, _, _ := repairFixture(t, false) // autoReplace=false
	rep, err := RepairFromSource(context.Background(), root, root, []string{"server-configs"},
		logbus.New(50), Hooks{}, nil)
	if err != nil {
		t.Fatalf("配对修复失败：%v", err)
	}
	if len(rep.Replaced) != 1 {
		t.Fatalf("关掉自动替换也必须把这一半换回来（否则玩家永远起不来），实际 %+v", rep)
	}
	if len(rep.StaleKept) != 0 {
		t.Fatalf("配对修复不该出现「过期保留」，实际 %v", rep.StaleKept)
	}
}

// TestRepairFromSourceIsNeverWholeTree：没有点名任何包时**什么都不做**——
// 绝不能因为一个空参数就把整套受管资源按发布版本重铺一遍（那会换掉玩家自己改过的别的文件）。
func TestRepairFromSourceIsNeverWholeTree(t *testing.T) {
	root, _, asked := repairFixture(t, true)
	before := snapTree(t, root)
	if _, err := RepairFromSource(context.Background(), root, root, nil, logbus.New(20), Hooks{}, nil); err == nil {
		t.Fatal("没有点名受管包时必须报错（绝不整树重铺）")
	}
	if len(*asked) != 0 {
		t.Fatalf("一次取包都不该发生，实际 %v", *asked)
	}
	requireSameTree(t, before, snapTree(t, root))
}

// TestRepairFromSourceSourceUnreachableLeavesNothingBehind：取包失败时一个字节都不写、
// 一份备份都不留（比对/替换全在拿到权威字节之后，见 syncPackages 的注释）。
func TestRepairFromSourceSourceUnreachableLeavesNothingBehind(t *testing.T) {
	root, _, _ := repairFixture(t, true)
	before := snapTree(t, root)
	restore := StubForTest(nil, func(context.Context, string, string, []string, *logbus.Bus,
		func(string, int64, int64)) (toolchain.Outcome, []toolchain.Package, error) {
		return toolchain.Outcome{}, nil, os.ErrDeadlineExceeded
	}, true)
	defer restore()

	if _, err := RepairFromSource(context.Background(), root, root, []string{"server-configs"},
		logbus.New(20), Hooks{}, nil); err == nil {
		t.Fatal("取包失败必须把错误交上来（修不好 = 玩家起不来，不能静默）")
	}
	requireSameTree(t, before, snapTree(t, root))
	if _, err := os.Stat(filepath.Join(root, "server", "work", "dfo-lan", "runtime", "config-backup")); !os.IsNotExist(err) {
		t.Errorf("这一次没有替换发生，不该留下备份目录：%v", err)
	}
}
