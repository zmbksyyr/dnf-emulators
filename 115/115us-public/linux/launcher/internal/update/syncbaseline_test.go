// syncbaseline_test.go —— 「源还没有基线时，哪一种同步可以自动建立起点」的验收测试。
//
// 背景（业主 2026-10-06 现场 00:14）：他在设置里跟随的源换了（update-state.json 里那条基线属于
// 旧源），点界面上的「更新到最新」只得到一句「尚未建立更新基线，请先点「以此为起点」」——
// 玩家要的是更新，却被顶回一个"再做一步"的死路。修法在 CheckForSync：**同步到当前跟随源的最新**
// 这种意图（SyncToLatest）先用「以此为起点」同一份实现把当前状态记为起点，然后在同一次点击里继续；
// 而"回退/切换到一个具体提交"（SyncToCommit）必须仍然由玩家显式建立基线 —— 否则会把
// state.go 顶部那段审计警告重新引回来（本地落后甚至来自另一个仓库，却被记成"已同步"）。
package update

import (
	"context"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"dfolauncher/internal/logbus"
)

// 现场形态的替身：本机源码是旧内容（a.go=v1），上游现在给 v2；而 update-state.json 里那条基线
// 属于**另一个仓库**（业主现场是 gitgud.io/fuckworld/115），于是普通 Check 会判 NoBaseline。
func newSwitchedSourceCase(t *testing.T) (Options, string, string, *logbus.Bus) {
	t.Helper()
	const newSHA = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
	m := &mockGitLab{
		latestSHA: newSHA,
		commits:   []map[string]any{commit(newSHA, "fix(server): 改动")},
		diffs: []map[string]any{
			{"new_path": "server/work/dfo-lan/a.go", "old_path": "server/work/dfo-lan/a.go"},
		},
		files: map[string]string{"server/work/dfo-lan/a.go": "package a // v2"},
	}
	_, opt, root := newMockServer(t, m)
	log := logbus.New(80)
	opt.Log = log
	local := filepath.Join(root, "server", "work", "dfo-lan", "a.go")
	if err := os.MkdirAll(filepath.Dir(local), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(local, []byte("package a // v1"), 0o644); err != nil {
		t.Fatal(err)
	}
	// 这份 v1 是**上一次同步（从旧源）写下来的** —— 应用台账按内容记，与源无关。
	// 有了它，本地改动保护才认得出"本地没人动过"，本轮照常把 v1 收敛到 v2；
	// 没有台账时它走"问基线清单"那条路，而这里基线刚被推成新源的最新（清单里是 v2），
	// 于是会把本地那份判成"本地改动"而放过 —— 那是另一条用例的形状（localguard_test.go）。
	seedAppliedLedgerFiles(t, root, map[string]string{"server/work/dfo-lan/a.go": "package a // v1"})
	// 换过源的存量状态：基线记在另一个仓库上（不同仓库的 SHA 不可比 → 必须重建基线）。
	if err := SetBaseline(root, "https://gitgud.io/fuckworld/115", "main",
		"cccccccccccccccccccccccccccccccccccccccc"); err != nil {
		t.Fatal(err)
	}
	return opt, root, newSHA, log
}

// ① 「更新到最新 / 应用更新」（SyncToLatest）在源还没有基线时：先自动建立起点，**在同一次调用里
// 继续同步**，并且真的把本地内容收敛到上游最新 —— 不是"只建了个基线就收场"。
func TestCheckForSyncEstablishesMissingBaselineAndContinues(t *testing.T) {
	opt, root, newSHA, log := newSwitchedSourceCase(t)

	// 前提自检：普通 Check 就是业主现场那条死路（NoBaseline，什么都不做）。
	plain, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatalf("Check 失败：%v", err)
	}
	if !plain.NoBaseline || plain.HasUpdate {
		t.Fatalf("前提不成立：换源后应当判成没有基线且不做任何比较，实际 %+v", plain)
	}

	res, established, err := CheckForSync(context.Background(), opt, SyncToLatest)
	if err != nil {
		t.Fatalf("同步到最新这条路不该失败：%v", err)
	}
	if !established {
		t.Fatal("应当由 CheckForSync 自动建立起点（established=true）")
	}
	if res.NoBaseline {
		t.Fatalf("建立起点后不该再报没有基线：%+v", res)
	}
	// 基线必须落在**当前跟随的源**上，而不是把旧源那条留着。
	st, err := LoadState(root)
	if err != nil {
		t.Fatal(err)
	}
	if st.Endpoint != opt.Endpoint || st.BaselineSHA != newSHA {
		t.Fatalf("基线应落在当前跟随的源与它的最新提交上，实际 %+v", st)
	}
	// 日志里必须有那句话：玩家要能看出"启动器替我做了什么、为什么接着往下走"。
	text := logText(log)
	if !strings.Contains(text, "已把当前状态设为起点") {
		t.Fatalf("日志里应当写明自动建立了起点：\n%s", text)
	}

	// 「继续同步」的实证：这次就查出了可应用的变更（本地 a.go 还是 v1），并能真的应用。
	if !res.HasUpdate || len(res.Files) == 0 {
		t.Fatalf("建立起点后应当继续同步出可应用的变更，实际 %+v", res)
	}
	out, err := Apply(context.Background(), opt, res)
	if err != nil {
		t.Fatalf("Apply 失败：%v", err)
	}
	if out.Updated != 1 {
		t.Fatalf("应当更新 1 个文件，实际 %+v", out)
	}
	got, err := os.ReadFile(filepath.Join(root, "server", "work", "dfo-lan", "a.go"))
	if err != nil {
		t.Fatal(err)
	}
	if string(got) != "package a // v2" {
		t.Fatalf("本地内容应当已被上游最新覆盖，实际 %q", got)
	}
}

// ② 回退/切换到一个具体提交（SyncToCommit）在源还没有基线时：**不许**偷偷建立起点 ——
// 仍然如实返回 NoBaseline，由界面提示玩家点「以此为起点」。
//
// 这就是"换到另一个源"的危险形态：本地可能落后（甚至内容来自另一个仓库），自动把当前状态记成
// "已同步"会让此后删除与二进制回退永远不会发生（state.go 顶部那段 2026-10-04 审计结论）。
func TestCheckForSyncKeepsExplicitBaselineForCommitTarget(t *testing.T) {
	opt, root, newSHA, log := newSwitchedSourceCase(t)

	res, established, err := CheckForSync(context.Background(), opt, SyncToCommit)
	if err != nil {
		t.Fatalf("这条路不该报错（由调用方给出「请先点「以此为起点」」）：%v", err)
	}
	if established {
		t.Fatal("回退/切换到具体提交时不许自动建立起点")
	}
	if !res.NoBaseline {
		t.Fatalf("应当如实返回 NoBaseline，实际 %+v", res)
	}
	st, err := LoadState(root)
	if err != nil {
		t.Fatal(err)
	}
	if st.Endpoint != "https://gitgud.io/fuckworld/115" || st.BaselineSHA == newSHA {
		t.Fatalf("基线一个字节都不该被改写，实际 %+v", st)
	}
	if strings.Contains(logText(log), "已把当前状态设为起点") {
		t.Fatalf("这条路不该出现自动建立起点的日志：\n%s", logText(log))
	}
}

// ③ 同一个源已经有基线时，CheckForSync 既不该重建、也不该改写它（改名同源那条口径也走这里：
// config.SameUpdateRepo 让旧名记下的基线继续可用，见 renamed_source_test.go）。
func TestCheckForSyncKeepsExistingBaseline(t *testing.T) {
	opt, root, newSHA, _ := newSwitchedSourceCase(t)
	// 把基线改成本源的最新提交（等价于"已经同步过"）。
	if err := SetBaseline(root, opt.Endpoint, opt.Branch, newSHA); err != nil {
		t.Fatal(err)
	}

	res, established, err := CheckForSync(context.Background(), opt, SyncToLatest)
	if err != nil {
		t.Fatalf("CheckForSync 失败：%v", err)
	}
	if established {
		t.Fatal("已经有基线时不该再建立一次起点")
	}
	if res.NoBaseline {
		t.Fatalf("基线属于当前源，不该判成没有基线：%+v", res)
	}
	st, _ := LoadState(root)
	if st.Endpoint != opt.Endpoint || st.BaselineSHA != newSHA {
		t.Fatalf("已有基线不该被改写，实际 %+v", st)
	}
}

// ④ 源码级守门：把"哪种动作会自动建立起点"钉在**接线处**（cmd/launcher/main.go 的 runServerUpdate）。
//
// 判据本身已被上面三条用例覆盖，但"哪个按钮走哪个意图"是在 cmd/launcher 里那句
// syncKind 赋值上决定的，而那个包带要求提权的 rsrc.syso、测试二进制起不来（与本仓
// internal/buildenv/guard_test.go 同一手法）。这里只钉两件事：
//   - 默认是 SyncToLatest（「应用更新」update.apply 与「更新到最新」= update.switch 勾选跟随最新）；
//   - 只有 action == "rollback"（回退到玩家另选的提交）改成 SyncToCommit。
func TestLauncherKeepsItemSwitchBaselineExplicit(t *testing.T) {
	const rel = "../../cmd/launcher/main.go"
	src, err := os.ReadFile(rel)
	if err != nil {
		t.Skipf("找不到启动器源码 %s（单测只保证同仓可跑）：%v", rel, err)
	}
	text := string(src)
	i := strings.Index(text, "runServerUpdate := func(")
	if i < 0 {
		t.Fatal("cmd/launcher/main.go 里找不到 runServerUpdate 的定义")
	}
	body := text[i:]
	if j := strings.Index(body, "\n\t}\n"); j >= 0 {
		body = body[:j]
	}
	// 自检切片：必须是这一个闭包（含它的收尾），否则下面的断言会空转。
	//
	// 锚点（2026-10-06 三段式改动）：runServerUpdate 现在只负责"暂存 + 按会话状态决定何时落地"，
	// `ensureServerProgram(root, log, app, reason)` 那一句已经挪进 applyStaged（它要能在空闲钩子里
	// 也跑），所以这里改用本次改动之后仍然留在本闭包里的那两句当锚点。
	if !strings.Contains(body, "update.Stage(ctx, opt, res)") ||
		!strings.Contains(body, "update.DecideAfterStage(sessionBusy())") {
		t.Fatalf("runServerUpdate 切片不成立（锚点/终止符错位）:\n%s", body)
	}
	if !strings.Contains(body, "syncKind := update.SyncToLatest") {
		t.Error("runServerUpdate 默认必须是 SyncToLatest：玩家点的「应用更新」/「更新到最新」要的是" +
			"同步到当前跟随源的最新，没有基线时应当自动建立起点并在同一次点击里继续")
	}
	rb := body[strings.Index(body, `if action == "rollback" {`):]
	if j := strings.Index(rb, "}"); j >= 0 {
		rb = rb[:j]
	}
	if !strings.Contains(rb, "update.SyncToCommit") {
		t.Error("只有 action == \"rollback\"（回退到玩家另选的提交）必须用 SyncToCommit：" +
			"这条路自动建立起点会把本地落后的源码记成「已同步」（见 state.go 顶部的审计结论）")
	}
}
