package buildenv

import (
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
)

// TestEnsureDoesNotCompile：源码级守门 —— "准备编译环境"这条路上**不许出现任何编译器调用**。
//
// 业主 2026-10-05 的硬性要求是"默认绝不编译"：默认路径（开始游戏、启动静默准备）
// 由 internal/prebuilt 的守门测试钉住；本包是**唯一**新增的编译能力，
// 所以还要钉住它自己的边界 ——
//
//   - buildenv.go / ensure.go（State / Estimate / Ensure：只读探测与取预编译包）里出现任何一个
//     编译器调用点，都意味着"点一下就下载"变成了"点一下就编译"；
//   - ipc.go 只允许调本包的 Build（用户在界面上**显式**点「下载并编译」才走那条分支），
//     不许自己拼命令行；
//   - 真正碰编译器的只有 build.go 一个文件（serverbuild.Build 与 runGo 都在这里）。
//
// 与 internal/prebuilt 的 TestNoCompilerInLauncherPath 同一手法：把"不许做的事"写成可执行的断言，
// 而不是只写在注释里。
func TestEnsureDoesNotCompile(t *testing.T) {
	_, thisFile, _, ok := runtime.Caller(0)
	if !ok {
		t.Fatal("拿不到测试文件路径")
	}
	dir := filepath.Dir(thisFile)

	// 这些字符串代表"真的去调编译器了"。
	forbidden := []string{
		"serverbuild.Build(",
		"runGo(",
		`"build", "-trimpath"`,
		"proc.Command",
		"exec.Command",
	}
	for _, name := range []string{"buildenv.go", "ensure.go", "ipc.go"} {
		body, err := os.ReadFile(filepath.Join(dir, name))
		if err != nil {
			t.Fatalf("读 %s 失败：%v", name, err)
		}
		text := string(body)
		for _, bad := range forbidden {
			if strings.Contains(text, bad) {
				t.Errorf("%s 里出现编译器调用点 %q：准备编译环境这条路只许下载，不许编译", name, bad)
			}
		}
	}

	// 反证：真的存在编译能力的实现文件，否则上面那段扫了个空。
	build, err := os.ReadFile(filepath.Join(dir, "build.go"))
	if err != nil {
		t.Fatalf("读 build.go 失败：%v", err)
	}
	if !strings.Contains(string(build), "serverbuild.Build(") {
		t.Error("build.go 里应当有唯一的编译调用点（serverbuild.Build）")
	}
	if !strings.Contains(string(build), `"build", "-trimpath"`) {
		t.Error("build.go 里应当有编排 CLI 的编译调用点")
	}
}

// TestBuildSourceWiringEmitsNoCompilerCall：启动器侧的薄接线（cmd/launcher/buildsource.go）
// 不许自己碰编译器 —— 它只该把 RPC 转给本包的 IPC 分发（界面上"点一下才下载/编译"）。
//
// 这条与 internal/prebuilt 的 TestNoCompilerInLauncherPath 互补：那边扫的是玩家路径
// （整个 cmd/launcher 都不许出现编译调用），这里额外点名新加的那个文件。
func TestBuildSourceWiringEmitsNoCompilerCall(t *testing.T) {
	_, thisFile, _, ok := runtime.Caller(0)
	if !ok {
		t.Fatal("拿不到测试文件路径")
	}
	wiring := filepath.Join(filepath.Dir(thisFile), "..", "..", "cmd", "launcher", "buildsource.go")
	body, err := os.ReadFile(wiring)
	if err != nil {
		t.Skipf("找不到 %s（单测只保证同仓可跑）：%v", wiring, err)
	}
	text := string(body)
	for _, bad := range []string{"serverbuild.Build(", "runGo(", "go build", "goExe", `"build", "-trimpath"`} {
		if strings.Contains(text, bad) {
			t.Errorf("cmd/launcher/buildsource.go 里出现 %q：接线层不许夹带编译动作", bad)
		}
	}
	if !strings.Contains(text, "buildenv.IPC{") {
		t.Error("接线应当把请求交给 buildenv.IPC 分发（唯一实现处）")
	}
}

// TestBuildSourceRPCIsWiredInMain 钉住 2026-10-05 真机撞上的缺陷：
//
// buildsource.go 里的 registerBuildSource 是「从源码编译服务端」的唯一 RPC 入口
// （界面开发者页的「只下载编译环境 / 下载并编译」），但 main.go 里**从来没有调用它**，
// 玩家点下去得到「未知方法: server.buildFromSource」—— 整条编译能力等于不存在，
// 而 buildsource.go 自己的注释早就写着"加这一行之前本函数不会被调用"。
//
// 为什么不放在 cmd/launcher 里测：那个包带 requireAdministrator 的 rsrc.syso，
// 它的测试二进制在非管理员终端起不来（本仓该包因此没有测试文件）。所以按本文件
// 既有风格做源码级守门，路径口径与 TestBuildSourceWiringEmitsNoCompilerCall 一致。
func TestBuildSourceRPCIsWiredInMain(t *testing.T) {
	thisFile, err := filepath.Abs("guard_test.go")
	if err != nil {
		t.Fatalf("定位本测试文件失败：%v", err)
	}
	mainSrc := filepath.Join(filepath.Dir(thisFile), "..", "..", "cmd", "launcher", "main.go")
	body, err := os.ReadFile(mainSrc)
	if err != nil {
		t.Fatalf("读 cmd/launcher/main.go 失败：%v", err)
	}
	if !strings.Contains(string(body), "registerBuildSource(") {
		t.Fatal("cmd/launcher/main.go 必须调用 registerBuildSource()，否则界面点「从源码编译」会得到「未知方法: server.buildFromSource」")
	}
	wiring := filepath.Join(filepath.Dir(thisFile), "..", "..", "cmd", "launcher", "buildsource.go")
	wb, err := os.ReadFile(wiring)
	if err != nil {
		t.Fatalf("读 cmd/launcher/buildsource.go 失败：%v", err)
	}
	if !strings.Contains(string(wb), `"server.buildFromSource"`) {
		t.Fatal("cmd/launcher/buildsource.go 必须注册 server.buildFromSource")
	}
}

// launcherSrc 读 cmd/launcher 下的一个源文件（本包这几条源码级守门共用同一套路径口径）。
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

// cutFrom 从 src 里 anchor 之后一直截到第一次出现的 terminator（找不到就截到结尾）。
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

// TestRebuildButtonAlwaysCompiles 钉住业主 2026-10-06 的硬性要求：
// 「编译服务端」（RPC server.rebuild）必须是**强制编译**按钮 —— 不做"能不能编"的自我评估、
// 不回落发布清单的预编译程序；编不出来就大声失败，绝不静默无操作。
//
// 现场（业主日志 00:13）：点这个按钮只留下资源检查那一行「版本 ID 未变…跳过逐文件校验：零网络、
// 零写入…」—— 因为那时它走的是 ensureServerProgram 这个"能编就编、不能编就取"的决策点，
// 业主的整合包两件都物化不了 → 落到 ensurePrebuiltServer → 受管资源的版本 ID 闸门又判"未变"，
// 于是整次点击零网络、零写入，玩家看到的只有"什么都没发生"。
//
// 为什么是源码级断言而不是行为测试：cmd/launcher 带一份 requestedExecutionLevel="highestAvailable"
// 的 rsrc.syso，它的测试二进制在非管理员终端里起不来（本仓该包因此没有测试文件）——
// 与本文件既有的 TestBuildSourceRPCIsWiredInMain 同一手法、同一路径口径。
func TestRebuildButtonAlwaysCompiles(t *testing.T) {
	// ① 按钮的 handler 必须调强制编译，且不许出现"决策点 / 预编译包"那两个调用。
	mainSrc := launcherSrc(t, "main.go")
	handler := cutFrom(t, mainSrc, `app.Handle("server.rebuild"`, "\n\t})")
	// 自检切片对不对：handler 必须真的是那一段（含它的收尾），否则下面的断言会空转。
	if !strings.Contains(handler, "return map[string]any{\"started\": true}, nil") {
		t.Fatalf("handler 切片不成立（锚点/终止符错位）：\n%s", handler)
	}
	if !strings.Contains(handler, "forceCompileServer(") {
		t.Error("server.rebuild 必须调用 forceCompileServer（强制编译），否则「编译服务端」会退化成" +
			"\"能编就编、不能编就取\"——业主 2026-10-06 要的是一个强制编译按钮")
	}
	for _, bad := range []string{"ensureServerProgram(", "ensurePrebuiltServer("} {
		if strings.Contains(handler, bad) {
			t.Errorf("server.rebuild 里不许出现 %q：那是自动路径（能编就编、不能编就取预编译程序），"+
				"带着版本 ID 闸门，点一下可能零网络零写入", bad)
		}
	}

	// ② 强制编译自己的实现里不许问那个判据、也不许回落预编译；而且必须真的走到 Ensure + Build。
	syncSrc := launcherSrc(t, "syncbuild.go")
	force := cutFrom(t, syncSrc, "func forceCompileServer(", "\n}\n")
	// 自检切片：必须是这一个函数（不是整份文件的后半段），且不许把别的函数裹进来。
	if !strings.Contains(force, "return true, nil") || strings.Contains(force, "func ensureServerProgram(") {
		t.Fatalf("forceCompileServer 切片不成立（锚点/终止符错位）：\n%s", force)
	}
	for _, bad := range []string{"compileEnvAvailable(", "CompileEnvAvailable(", "ensurePrebuiltServer(", "ensureServerProgram("} {
		if strings.Contains(force, bad) {
			t.Errorf("forceCompileServer 里出现 %q：强制编译不做自我评估、也不回落预编译程序", bad)
		}
	}
	if !strings.Contains(force, "compileServerFromSource(") {
		t.Error("forceCompileServer 必须走 compileServerFromSource（备齐环境 → 编译 → 切换 server_binary 的唯一实现）")
	}

	// ③ 那份共用实现必须真的调 buildenv.Ensure 与 buildenv.Build（否则"强制编译"只是文案），
	//    且同样不许在里面夹带判据/预编译回落（判据只在调用方 ensureServerProgram 里问）。
	shared := cutFrom(t, syncSrc, "func compileServerFromSource(", "\n}\n")
	if !strings.Contains(shared, "return res, nil") || strings.Contains(shared, "func forceCompileServer(") {
		t.Fatalf("compileServerFromSource 切片不成立（锚点/终止符错位）：\n%s", shared)
	}
	for _, want := range []string{"buildenv.Ensure(", "buildenv.Build(", "config.SetServerBinary("} {
		if !strings.Contains(shared, want) {
			t.Errorf("compileServerFromSource 里缺少 %q：强制编译必须备齐环境 → 编译 → 把 server_binary 切到新程序", want)
		}
	}
	for _, bad := range []string{"compileEnvAvailable(", "CompileEnvAvailable(", "ensurePrebuiltServer("} {
		if strings.Contains(shared, bad) {
			t.Errorf("compileServerFromSource 里出现 %q：判据与预编译回落只属于自动路径（ensureServerProgram）", bad)
		}
	}
}

// TestRebuildButtonDownloadIsBackground 钉住业主 2026-10-06 的核心要求：
// 「下载改为后台下载，不要弹窗占着，大家可以一边玩一边下」。
//
// 具体到代码上，这四个条件缺一不可（都在 server.rebuild 这一段里）：
//
//	① 阶段①（取/解压编译环境）必须走 internal/buildqueue 的单飞入口（TryBeginFetch）——
//	   连点两次不许下两遍 141 MB；并且必须交给 prepareCompileEnv（只下载/解压、不编译）；
//	② 这一段**不许出现任何模态**：不许调 emitSetupStep / setup.begin / setup.step
//	   （那三个是"打开启动器时准备环境"的整屏遮罩，会把玩家挡在外面）；
//	③ 这一段**不许有 guardIdle** —— 会话运行时点这个按钮必须能开始后台下载
//	   （旧实现在最前面就 guardIdle，运行中直接拒绝：玩家既下不了、也被挡在编译之外）；
//	④ 阶段②仍然必须是强制编译（forceCompileServer），且排在 DecideAfterFetch 的决策之后。
func TestRebuildButtonDownloadIsBackground(t *testing.T) {
	handler := cutFrom(t, launcherSrc(t, "main.go"), `app.Handle("server.rebuild"`, "\n\t})")
	if !strings.Contains(handler, `return map[string]any{"started": true}, nil`) {
		t.Fatalf("handler 切片不成立（锚点/终止符错位）：\n%s", handler)
	}
	for _, want := range []string{
		"buildTask.TryBeginFetch(",
		"prepareCompileEnv(",
		"buildqueue.DecideAfterFetch(",
		"forceCompileServer(",
	} {
		if !strings.Contains(handler, want) {
			t.Errorf("server.rebuild 里缺少 %q：阶段①必须走后台单飞入口，"+
				"阶段②必须按 DecideAfterFetch 的结论落到强制编译", want)
		}
	}
	for _, bad := range []string{"emitSetupStep(", "setup.begin(", "setup.step(", "guardIdle("} {
		if strings.Contains(handler, bad) {
			t.Errorf("server.rebuild 里出现 %q：下载编译环境必须在后台、非模态、不要求会话空闲 "+
				"（业主 2026-10-06：「不要弹窗占着，大家可以一边玩一边下」）", bad)
		}
	}
}

// TestQueuedCompileHangsOnSessionStopHook 钉住业主 2026-10-06 的第二条口径：
// 「…仍必须在环境空闲时可以在启动前检查是否存在候选，**或者停止游戏监听到之后进行**」。
//
// "停止游戏监听到"必须挂在既有的那个收口上：run.Session 的阶段变化回调里
// `phase == run.PhaseIdle`（手动「停止游戏」与「退出游戏后自动停服」最后都走它），
// 而不是新加一个定时轮询或第二个停止机制。
func TestQueuedCompileHangsOnSessionStopHook(t *testing.T) {
	mainSrc := launcherSrc(t, "main.go")
	if !strings.Contains(mainSrc, "if phase == run.PhaseIdle {") {
		t.Fatal("main.go 的会话阶段回调里必须按 PhaseIdle 触发（那是停止/自动停服的唯一收口）")
	}
	// session 回调那一段：必须调用 onSessionIdle，而不是别的东西。
	cb := cutFrom(t, mainSrc, "session = run.New(repoRoot(), log, func(phase run.Phase, detail string) {", "\n\t\t\t})")
	if !strings.Contains(cb, "onSessionIdle()") {
		t.Errorf("会话阶段回调里必须调用 onSessionIdle()：\n%s", cb)
	}
	// onSessionIdle 本体：排队中的编译由 runQueuedCompile 执行；退出时不再开始编译；不许用定时器。
	hook := cutFrom(t, mainSrc, "onSessionIdle = func() {", "\n\t}")
	if !strings.Contains(hook, "runQueuedCompile(") {
		t.Errorf("onSessionIdle 必须调用 runQueuedCompile（排队中的编译在这里接着做完）：\n%s", hook)
	}
	if !strings.Contains(hook, "launcherQuitting.Load()") {
		t.Errorf("onSessionIdle 必须在退出中放弃排队编译（并留一行日志）：\n%s", hook)
	}
	for _, bad := range []string{"time.Sleep", "time.NewTicker", "time.After", "for {"} {
		if strings.Contains(hook, bad) {
			t.Errorf("onSessionIdle 里出现 %q：停止钩子必须是事件驱动，不许轮询/定时器", bad)
		}
	}
}

// TestPostUpdateCompileIsBackgroundAndVerifiesPair 钉住 2026-10-06 的两条追加口径。
//
// ①「编译组件下载进度不要遮罩，当道这俩框中间」：**更新之后自动触发的那次编译**必须与手动
// 「强制编译服务端」走同一条**非模态**出口（compileServerFromSource 的 background=true）——
// ensureServerProgram 这一段里不许出现任何整屏准备遮罩（setup.begin / setup.step / emitSetupStep）。
// 那块遮罩只留给"打开启动器时的静默准备"（autoPrepare → 预编译程序）。
//
// ②「编译成功 ≠ 这一对能跑」（业主日志 02:02）：点了「强制编译服务端」，编译成功、程序也切过去了，
// 紧接着「开始游戏」仍然报 `Unknown profile key or invalid value: DFO_ATTUNEMENT_QUANTITY_MULTIPLIER`
// —— 因为那份 configs 比程序**和源码**都新，重编修不好它。所以：
//   - compileServerFromSource 收尾必须先 verifyProgramPair，再打印"已…并启用本地服务端"的成功结论；
//   - 走预编译程序那条路（RoutePrebuilt）同样要复核。
func TestPostUpdateCompileIsBackgroundAndVerifiesPair(t *testing.T) {
	syncSrc := launcherSrc(t, "syncbuild.go")

	post := cutFrom(t, syncSrc, "func ensureServerProgram(", "\n}\n")
	if !strings.Contains(post, "verifyProgramPair(") || !strings.Contains(post, "DecideProgramRoute(") {
		t.Fatalf("ensureServerProgram 切片不成立（锚点/终止符错位，或少了判据/复核）：\n%s", post)
	}
	// 判据收敛到 internal/buildenv（可单测），本文件不再自己判。
	if !strings.Contains(post, `compileServerFromSource(root, log, app, "按源码编译", true)`) {
		t.Error("更新之后的自动编译必须以 background=true 调用 compileServerFromSource：" +
			"它要和手动「强制编译服务端」走同一条非模态出口（业主 2026-10-06：" +
			"「编译组件下载进度不要遮罩，当道这俩框中间」）")
	}
	for _, bad := range []string{"setup.begin(", "setup.step(", "emitSetupStep(", "compileEnvAvailable("} {
		if strings.Contains(post, bad) {
			t.Errorf("ensureServerProgram 里出现 %q：更新后的自动编译必须非模态（进度走 buildenv.progress"+
				" + server.rebuild.phase 底部状态条），整屏遮罩只留给打开启动器时的静默准备", bad)
		}
	}
	// 预编译那条路也要复核这一对（发布方的程序同样可能比盘上的配置旧）：
	// 编译那条路在 compileServerFromSource 收尾复核（见下），这里单独钉预编译分支。
	prebuilt := cutFrom(t, post, "case buildenv.RoutePrebuilt:", "return ready && err == nil, false, err")
	if !strings.Contains(prebuilt, "verifyProgramPair(") {
		t.Errorf("走预编译程序那条路（RoutePrebuilt）同样要复核「程序 ⇄ 配置」：\n%s", prebuilt)
	}

	shared := cutFrom(t, syncSrc, "func compileServerFromSource(", "\n}\n")
	iVerify := strings.Index(shared, "verifyProgramPair(")
	iSuccess := strings.Index(shared, `"已%s并启用本地服务端`)
	if iVerify < 0 || iSuccess < 0 || iVerify > iSuccess {
		t.Errorf("compileServerFromSource 必须先 verifyProgramPair 再打印「已…并启用本地服务端」"+
			"（02:02 现场：编译成功、程序切过去了，启动仍然报同一个键）：\n%s", shared)
	}
	// 复核失败时必须把错误交回调用方（而不是吞掉后照样报成功）。
	if !strings.Contains(shared, "return res, fmt.Errorf(") {
		t.Errorf("复核不通过时必须把可行动的报错交回调用方：\n%s", shared)
	}
}

// TestPreStartHookNeverCompilesOnPlayerPath 钉住业主的硬性边界：
// 「开始游戏」这条路**绝不编译**（业主 2026-10-05），启动前的那个检查只许做本地动作。
//
// 允许的两件事（业主 2026-10-06 追加）：
//   - 有排队的编译（前提是阶段①已经把编译环境备齐）→ 在后台接着编译（不是这次启动去编译）；
//   - 盘上有"已编好但没启用"的候选程序 → 发布并启用它（纯粹的文件发布 + 配置切换）。
//
// 不许的：任何下载（buildenv.Ensure / toolchain）、任何编译（buildenv.Build /
// compileServerFromSource / serverbuild.Build），也不许碰预编译程序那条路（prebuilt）。
func TestPreStartHookNeverCompilesOnPlayerPath(t *testing.T) {
	mainSrc := launcherSrc(t, "main.go")
	start := cutFrom(t, mainSrc, `app.Handle("game.start"`, "\n\t})")
	if !strings.Contains(start, "beforeSessionStart(") {
		t.Fatal("game.start 必须调用 beforeSessionStart（启动前的候选检查/排队编译）")
	}

	syncSrc := launcherSrc(t, "syncbuild.go")
	hook := cutFrom(t, syncSrc, "func beforeSessionStart(", "\n}\n")
	if !strings.Contains(hook, "return nil") || strings.Contains(hook, "func forceCompileServer(") {
		t.Fatalf("beforeSessionStart 切片不成立（锚点/终止符错位）：\n%s", hook)
	}
	for _, want := range []string{"buildqueue.StageBuild", "runQueuedCompile(", "activateBuiltCandidate("} {
		if !strings.Contains(hook, want) {
			t.Errorf("beforeSessionStart 里缺少 %q：阶段②在跑就不启动、有排队就接着编、有候选就启用", want)
		}
	}
	for _, bad := range []string{
		"buildenv.Ensure(", "buildenv.Build(", "compileServerFromSource(",
		"serverbuild.Build(", "toolchain.", "prebuilt.",
	} {
		if strings.Contains(hook, bad) {
			t.Errorf("beforeSessionStart 里出现 %q：启动前的检查只许做本地动作 —— "+
				"编译环境没物化时不许下载、不许编译（业主硬性要求：玩家路径绝不编译）", bad)
		}
	}

	// 候选的启用必须复用既有的候选/发布约定，不许自己拼一条路径（"不新造一个候选概念"）。
	act := cutFrom(t, syncSrc, "func activateBuiltCandidate(", "\n}\n")
	for _, want := range []string{
		"serverbuild.CandidatePath(", "serverbuild.PublishPVFDefault(",
		"serverbuild.PVFDefaultRel", "config.SetServerBinary(",
	} {
		if !strings.Contains(act, want) {
			t.Errorf("activateBuiltCandidate 里缺少 %q：候选的发布/切换必须复用 serverbuild 的既有约定", want)
		}
	}
	if strings.Contains(act, "wireprobe-handoff-source") {
		t.Error("activateBuiltCandidate 里写死了候选文件名：应当用 serverbuild.CandidatePath（既有约定只有一处）")
	}
}
