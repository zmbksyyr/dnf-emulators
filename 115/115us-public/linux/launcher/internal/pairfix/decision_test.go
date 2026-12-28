// decision_test.go —— 「启动路径只交决定、修复只在玩家点『修复』之后」这条新形状的行为验收。
//
// 业主 2026-10-06 决策（原话）：「不需要（打开启动器时静默自愈），只需要在有问题的时候提示玩家，
// 然后给出修复或取消按钮即可」。所以配对修复的**实体逻辑一个字都没变**（pairfix_test.go 那些
// 取包/备份/复核/单飞/闸门用例全部照旧），变的是**谁来点火**：以前是启动路径自己点，现在是玩家点。
// 这一条用例把三件事按顺序钉死：
//
//	① 点「开始游戏」遇到不匹配：**零网络、零写入**，只把结构化结论（键 / 路径 / 处置 / 后果）交出来；
//	② 玩家点「取消」：同样一个字节都不写（前端在这条路上一个 RPC 都不调，就是"什么都不做"）；
//	③ 玩家点「修复」：这时才走 server.pairRepair 的实现（EnsureMatching）—— 换前备份、换完复核；
//	   复核通过 ⇒ 紧接着那次"继续启动"会被同一条守卫放行（这就是"修好之后继续启动"的判据）。
package pairfix

import (
	"context"
	"strings"
	"testing"

	"dfolauncher/internal/check"
	"dfolauncher/internal/logbus"
)

// TestStartReturnsDecisionWithoutTouchingAnything 是新形状的主用例（替代旧的"启动即自动修"）。
func TestStartReturnsDecisionWithoutTouchingAnything(t *testing.T) {
	release := cleanRelease()
	f := newFixture(t, probeModel{unknownKey: fieldKey}, release)
	// 账本证明盘上这份配置被发布通道之外的东西改过 ⇒ 方向判据是"配置那一半"。
	writeLedger(t, f.root, strings.Repeat("ab", 32))
	before := snapTree(t, f.root)

	// ① 启动路径拿到的就是这份结论（cmd/launcher 的 game.start 把它返回给界面，界面弹「修复 / 取消」）。
	m := check.PairCheck(f.root)
	if m == nil {
		t.Fatal("程序不认这些键时必须给出结论（守卫先短路才是「什么都不做」的前提）")
	}
	d := m.Decision()
	if len(d.Keys) != 1 || d.Keys[0] != fieldKey {
		t.Errorf("确认框必须点名那个键，得到 %v", d.Keys)
	}
	if d.ProfileRel != profileRel {
		t.Errorf("确认框里的配置路径应当是包根相对路径 %q，得到 %q", profileRel, d.ProfileRel)
	}
	if d.Advice == "" || d.Consequence == "" {
		t.Errorf("确认框必须同时给「怎么办」与「不办会怎样」：advice=%q consequence=%q", d.Advice, d.Consequence)
	}
	if len(release.asked) != 0 {
		t.Fatalf("守卫只许问程序本人，一个包都不许取（零网络），实际 %v", release.asked)
	}
	if f.probes != 1 {
		t.Errorf("只该问程序本人一次，实际 %d 次", f.probes)
	}
	requireUntouched(t, before, snapTree(t, f.root))
	if note := LastRepairNote(f.root); note != "" {
		t.Errorf("还没修就不该有「修复说明」（否则体检行会凭空说修过）：%s", note)
	}

	// ② 玩家点「取消」= 前端一个 RPC 都不调（在这里就是"接着什么都不做"）：
	//    盘上仍然逐字节未变、零请求、也不再打扰程序本人。
	requireUntouched(t, before, snapTree(t, f.root))
	if len(release.asked) != 0 {
		t.Fatalf("取消之后不许有任何取包，实际 %v", release.asked)
	}
	if f.probes != 1 {
		t.Errorf("取消不该再问程序本人，实际 %d 次", f.probes)
	}
	if note := LastRepairNote(f.root); note != "" {
		t.Errorf("取消不该留下任何修复痕迹：%s", note)
	}

	// ③ 玩家点「修复」：这时才走 server.pairRepair 那份实现（EnsureMatching + 同一个闸门）。
	if err := EnsureMatching(context.Background(), Options{Root: f.root, Log: logbus.New(80), Mismatch: m}); err != nil {
		t.Fatalf("玩家点「修复」之后这一次必须修好（业主：更新启动器后玩家要能正常玩）：%v", err)
	}
	if len(release.asked) != 1 || strings.Join(release.asked[0], ",") != ConfigsPackage {
		t.Fatalf("只该按方向取回 %s，实际 %v", ConfigsPackage, release.asked)
	}
	// 修完之后这一对读得通 ⇒ 紧接着那次"继续启动"会被同一条守卫放行（这就是"修复后继续启动"）。
	if again := check.PairCheck(f.root); again != nil {
		t.Fatalf("复核通过之后同一条守卫必须放行（界面就是靠它把那次启动接着做完）：%+v", again)
	}
	note := LastRepairNote(f.root)
	if !strings.Contains(note, "按发布源修复过") || !strings.Contains(note, backupDir) {
		t.Errorf("修过之后体检行必须说清修过什么、备份在哪：\n%s", note)
	}
}

// TestCancelIsTheOnlyPathThatWritesNothing 把"取消"的判据单独钉一遍：**唯一**会写盘的入口是
// EnsureMatching（server.pairRepair 调的），而它只由玩家点「修复」触发 —— 也就是说，
// 只要没调它，盘上就一个字节都不会变（界面上的「取消」正是"不调它"）。
func TestCancelIsTheOnlyPathThatWritesNothing(t *testing.T) {
	release := cleanRelease()
	f := newFixture(t, probeModel{unknownKey: fieldKey}, release)
	writeLedger(t, f.root, strings.Repeat("ab", 32))
	before := snapTree(t, f.root)

	// 只做"启动路径会做的事"：问一次守卫、把结论变成载荷。这中间没有任何写入/取包。
	if m := check.PairCheck(f.root); m != nil {
		_ = m.Decision()
	} else {
		t.Fatal("用例前提不成立：这一对应当被判为不匹配")
	}
	requireUntouched(t, before, snapTree(t, f.root))
	if len(release.asked) != 0 {
		t.Fatalf("「提示玩家」这条路上不许取包，实际 %v", release.asked)
	}
}
