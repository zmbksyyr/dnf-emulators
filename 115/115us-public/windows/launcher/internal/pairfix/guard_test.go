// guard_test.go —— 配对修复的两条"不许退化"的源码级守门（与 internal/buildenv/guard_test.go 同一手法）。
//
// 为什么是源码级断言：cmd/launcher 带一份 requestedExecutionLevel="highestAvailable" 的 rsrc.syso，
// 它的测试二进制在非管理员终端里起不来（本仓该包因此没有测试文件）；而这个包只做"取包 + 替换"，
// 界面侧的出口（模态遮罩 / 就绪忙标志）都在接线层。所以：
//
//	① 本包（修复的实体逻辑）里不许出现模态准备遮罩、不许碰 prebuilt 的忙标志、不许碰编译器、
//	   也不许出现 Python（业主 2026-10-06 原话：「我的要求是不要python」）；
//	② cmd/launcher 的接线（repairMismatchedPair）同样干净，而且是**唯一**实现处 ——
//	   不自己拼取包/替换，也不自己写"该换哪一半"的判据。
package pairfix

import (
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
)

// forbiddenInRepair 是"配对修复这条路上不许出现"的东西，逐条都有理由：
//
//	setup.begin( / setup.step( / emitSetupStep(：整屏"正在准备游戏环境"遮罩 —— 业主 2026-10-06
//	    明确要求非模态（「不要弹窗占着」），修复的进度只能走日志与按钮旁那句提示；
//	DefaultStatus：prebuilt 的那个"忙"标志，界面据此把「开始游戏」置灰 —— 玩家点开始游戏触发的
//	    修复如果把它置忙，按钮就会变成"没准备好"，与这次修复的目的正好相反；
//	buildenv. / serverbuild. / toolchain.Build：玩家路径绝不编译（业主 2026-10-05 硬性要求）；
//	exec.Command / "os/exec" / python.exe / python3 / "python"：业主原话「不要python」——
//	    判定问程序本人、取包走发布源的受管资源链路，这条路上一行 Python 都不许有。
var forbiddenInRepair = []string{
	"setup.begin(", "setup.step(", "emitSetupStep(", "DefaultStatus",
	"buildenv.", "serverbuild.", "toolchain.Build(",
	"exec.Command", `"os/exec"`, "python.exe", "python3", `"python"`,
}

// TestRepairNeverUsesModalMaskOrBusyFlag：修复的实体逻辑本身不许碰这些出口。
func TestRepairNeverUsesModalMaskOrBusyFlag(t *testing.T) {
	_, thisFile, _, ok := runtime.Caller(0)
	if !ok {
		t.Fatal("拿不到测试文件路径")
	}
	dir := filepath.Dir(thisFile)
	for _, name := range []string{"pairfix.go"} {
		body, err := os.ReadFile(filepath.Join(dir, name))
		if err != nil {
			t.Fatalf("读 %s 失败：%v", name, err)
		}
		text := string(body)
		for _, bad := range forbiddenInRepair {
			if strings.Contains(text, bad) {
				t.Errorf("%s 里出现 %q：配对修复必须非模态、不占就绪忙标志、不编译、不含 Python", name, bad)
			}
		}
	}
}

// launcherSrc 读 cmd/launcher 下的一个源文件（路径口径与 internal/buildenv 的守门测试一致）。
func launcherSrc(t *testing.T, name string) string {
	t.Helper()
	_, thisFile, _, ok := runtime.Caller(0)
	if !ok {
		t.Fatal("拿不到测试文件路径")
	}
	p := filepath.Join(filepath.Dir(thisFile), "..", "..", "cmd", "launcher", name)
	body, err := os.ReadFile(p)
	if err != nil {
		t.Fatalf("读 cmd/launcher/%s 失败：%v", name, err)
	}
	return string(body)
}

// cutFrom 从 src 里 anchor 之后截到第一次出现的 terminator（找不到就截到结尾）。
func cutFrom(t *testing.T, src, anchor, terminator string) string {
	t.Helper()
	// 本仓 core.autocrlf=true：同一份源码在不同工作树里可能是 CRLF，先把换行归一成 LF 再匹配；
	// 否则按 LF 写的终止符会找不到，切片一路截到文件结尾，下面的断言静默空转。
	src = strings.ReplaceAll(src, "\r\n", "\n")
	i := strings.Index(src, anchor)
	if i < 0 {
		t.Fatalf("源码里找不到锚点 %q", anchor)
	}
	rest := src[i:]
	if j := strings.Index(rest, terminator); j >= 0 {
		return rest[:j]
	}
	return rest
}

// TestRepairWiringIsNonModalAndTalksToPairfix：cmd/launcher 的接线必须
// ① 干净（非模态、不占忙标志、不编译、不含 Python），② 把处置交给本包（不自己拼一套）。
func TestRepairWiringIsNonModalAndTalksToPairfix(t *testing.T) {
	syncSrc := launcherSrc(t, "syncbuild.go")
	wiring := cutFrom(t, syncSrc, "func repairMismatchedPair(", "\n}\n")
	// 切片自检：必须真的是这一个函数（含它的收尾），否则下面的断言会空转。
	if !strings.Contains(wiring, "pairfix.EnsureMatching(") || strings.Contains(wiring, "func forceCompileServer(") {
		t.Fatalf("repairMismatchedPair 切片不成立（锚点/终止符错位）：\n%s", wiring)
	}
	for _, bad := range forbiddenInRepair {
		if strings.Contains(wiring, bad) {
			t.Errorf("repairMismatchedPair 里出现 %q：配对修复必须非模态、不占就绪忙标志、不编译、不含 Python", bad)
		}
	}
	// 判据与取包都只有一处实现：接线层只许调 check.PairCheck 与 pairfix.EnsureMatching。
	for _, want := range []string{"check.PairCheck(", "pairfix.EnsureMatching(", "Gate:"} {
		if !strings.Contains(wiring, want) {
			t.Errorf("repairMismatchedPair 里缺少 %q：判据要问守卫、取包与替换交给 internal/pairfix", want)
		}
	}
	if strings.Contains(wiring, "resources.") {
		t.Error("repairMismatchedPair 不该自己调 internal/resources：取包/备份/替换的实体逻辑只在 internal/pairfix 一处")
	}
	// 进度只许走既有那句非模态提示（prebuilt.progress = 「开始游戏」旁那行字），
	// 不许借用编译那套事件：buildenv.progress 的措辞是"后台准备编译环境"、server.rebuild.* 的
	// 措辞是"强制编译完成"，这次根本没编译 —— 用在这里就是骗玩家（业主点名不许的那件事）。
	if !strings.Contains(wiring, `"prebuilt.progress"`) {
		t.Errorf("修复的进度必须走既有的非模态提示（prebuilt.progress，「开始游戏」旁那行字）：\n%s", wiring)
	}
	for _, bad := range []string{"server.rebuild", "buildenv.progress"} {
		if strings.Contains(wiring, bad) {
			t.Errorf("repairMismatchedPair 里出现 %q：那是编译那套事件/措辞，配对修复没编译，用了就是骗玩家", bad)
		}
	}
}

// TestRepairIsOnlyWiredToTheRepairButton：**启动/更新/编译三处的自动修复已经按业主决策拆掉**。
//
// 业主 2026-10-06 原话：「不需要（打开启动器时静默自愈），只需要在有问题的时候提示玩家，然后给出
// 修复或取消按钮即可」。所以这条用例钉的就是**新形状**（旧的"三处都自动修"是刻意没有的，不是漏了）：
//
//	game.start        —— 只返回结构化决定（pairDecisionPayload(…,"start")），**绝不**调 repairMismatchedPair；
//	cli.go            —— 命令行弹不出对话框：只拒绝 + 打印同一条处置，同样不修；
//	两条收尾          —— 只复核 + 推同一条决定（promptPairRepair(…,"update"/"compile")），同样不修；
//	server.pairRepair —— 「修复」按钮的**唯一**入口：那里才调 repairMismatchedPair + pairRepairGate。
func TestRepairIsOnlyWiredToTheRepairButton(t *testing.T) {
	syncSrc := launcherSrc(t, "syncbuild.go")
	mainSrc := launcherSrc(t, "main.go")
	cliSrc := launcherSrc(t, "cli.go")

	// ① 「修复」按钮那条 RPC：异步注册（修复要联网取包，同步注册会把界面冻住），
	//    真的走到修复实体，带调度闸门，并且修完丢掉旧结论、重新问一次程序本人。
	if !strings.Contains(mainSrc, "app.HandleAsync(pairRepairRPC") {
		t.Error("main.go 里必须有唯一一处 app.HandleAsync(pairRepairRPC)：界面上的「修复」按钮就打到它" +
			"（必须异步：修复要联网取 1~2 个受管包）")
	}
	repair := cutFrom(t, mainSrc, "app.HandleAsync(pairRepairRPC", "\n\t})")
	for _, want := range []string{"repairMismatchedPair(", "pairRepairGate", "check.ForgetProfileVerdict(", "check.PairCheck("} {
		if !strings.Contains(repair, want) {
			t.Errorf("server.pairRepair 里缺少 %q：修复之后必须复核（丢掉旧结论、重新问过程序本人），"+
				"并且带调度闸门（会话在跑 / 正在编译时一个字节都不写）：\n%s", want, repair)
		}
	}

	// ② game.start：守卫证明读不通时返回**结构化决定**，既不修、也不报错。
	start := cutFrom(t, mainSrc, `app.Handle("game.start"`, "\n\t})")
	if !strings.Contains(start, "check.PairCheck(") {
		t.Errorf("game.start 必须先问守卫（check.PairCheck，直接问程序本人）：\n%s", start)
	}
	if !strings.Contains(start, "pairDecisionPayload(") || !strings.Contains(start, `"start"`) {
		t.Errorf("game.start 必须把结论变成 pairDecisionPayload(…, \"start\") 返回给界面（界面据此弹「修复 / 取消」）：\n%s", start)
	}
	if strings.Contains(start, "repairMismatchedPair(") {
		t.Error("game.start 里不许再调 repairMismatchedPair：业主 2026-10-06 决策明确「不需要静默自愈」，" +
			"修复只能由玩家点「修复」（server.pairRepair）触发")
	}

	// ③ 命令行：弹不出对话框 ⇒ 拒绝 + 打印同一条处置（且说明图形界面那边有那两个按钮），一个字节都不写。
	if !strings.Contains(cliSrc, "check.PairCheck(") {
		t.Error("cli.go（.cmd 入口 / --server-only）的启动路径必须先问守卫：会话编排程序读不懂配置就直接退出，" +
			"玩家只看到一句「启动失败」")
	}
	if !strings.Contains(cliSrc, "修复 / 取消") {
		t.Error("命令行这条路必须如实说清「命令行不能弹修复 / 取消对话框」，并指路图形界面 —— " +
			"否则玩家拿着一段处置说明不知道去哪儿点")
	}
	if strings.Contains(cliSrc, "repairMismatchedPair(") {
		t.Error("cli.go 里不许调 repairMismatchedPair：命令行没有可以问的玩家，不许自动改玩家的文件")
	}

	// ④ 两条收尾：复核之后**只推决定**（那一刻没有对话框开着，只能推事件），不换任何文件。
	for _, f := range []struct{ anchor, name, where string }{
		{"func ensureServerProgram(", "更新后把程序弄到位", `"update"`},
		{"func compileServerFromSource(", "编译收尾（编译成功 ≠ 这一对能跑）", `"compile"`},
	} {
		slice := cutFrom(t, syncSrc, f.anchor, "\n}\n")
		if !strings.Contains(slice, "verifyProgramPair(") {
			t.Errorf("%s 必须先复核这一对（02:02 现场：编译成功、程序切过去了，启动仍报同一个键）：\n%s", f.name, slice)
		}
		if !strings.Contains(slice, "promptPairRepair(") || !strings.Contains(slice, f.where) {
			t.Errorf("%s 复核不通过时必须把同一条决定推给玩家（promptPairRepair(…, %s)），"+
				"而不是自己换文件：\n%s", f.name, f.where, slice)
		}
		if strings.Contains(slice, "repairMismatchedPair(") {
			t.Errorf("%s 里不许再自动修复：业主 2026-10-06 决策「不需要静默自愈」，"+
				"这里只许提示（玩家点「修复」才走 server.pairRepair）：\n%s", f.name, slice)
		}
	}
}
