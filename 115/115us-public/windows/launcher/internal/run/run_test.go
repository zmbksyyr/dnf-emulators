package run

import (
	"errors"
	"net"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"testing"
	"time"

	"dfolauncher/internal/logbus"
	"dfolauncher/internal/svc"
)

// TestLogLaunchLineCapturesRunDirAndWarns 覆盖两件事：
//   - "Logs: <目录>" 被记成运行目录（后续核实客户端、导出诊断包都依赖它）；
//   - 脚本那句"已请求启动、不校验界面"的英文提示不能原样透出、更不能记成成功。
func TestLogLaunchLineCapturesRunDirAndWarns(t *testing.T) {
	log := logbus.New(50)
	s := New(`C:\fake`, log, nil)

	// 目录真实存在：LatestRunDir 只在目录还在时才采用记录（避免指向已被删掉的现场）
	runDir := filepath.Join(t.TempDir(), "roles_demo_20260919_170555_593160_next37")
	if err := os.MkdirAll(runDir, 0o755); err != nil {
		t.Fatal(err)
	}
	s.logLaunchLine("Logs: " + runDir)
	s.logLaunchLine("Client launch requested. UI/gameplay acceptance remains separate.")
	s.logLaunchLine("Server listening on 127.0.0.1:7001 and 127.0.0.2:7419")

	if got := s.RunDir(); got != runDir {
		t.Fatalf("RunDir = %q，want %q", got, runDir)
	}
	if got := s.LatestRunDir(); got != runDir {
		t.Fatalf("LatestRunDir 应优先用记下的运行目录，got %q", got)
	}

	lines := log.Snapshot()
	if len(lines) != 3 {
		t.Fatalf("日志条数 = %d，want 3", len(lines))
	}
	if lines[0].Level != "info" || !strings.Contains(lines[0].Text, "本次运行日志目录") {
		t.Errorf("第 1 条应记录运行目录：%+v", lines[0])
	}
	if lines[1].Level != "warn" {
		t.Errorf("英文成功提示应降级为警告：%+v", lines[1])
	}
	if strings.Contains(lines[1].Text, "UI/gameplay") {
		t.Errorf("不应把英文原文透给玩家：%+v", lines[1])
	}
	if lines[2].Level != "info" || !strings.Contains(lines[2].Text, "Server listening") {
		t.Errorf("其它输出应照常转发：%+v", lines[2])
	}
}

// TestLatestRunDirFallsBackToNewestRoles 覆盖"本次没记下目录"时的回退：
// 取 runtime 下最新的 roles_* 目录，且不误取 storage 之类。
func TestLatestRunDirFallsBackToNewestRoles(t *testing.T) {
	root := t.TempDir()
	base := filepath.Join(root, "server", "work", "dfo-lan", "runtime")

	older := filepath.Join(base, "roles_old_20260918_183001_873245_next37")
	newer := filepath.Join(base, "roles_new_20260919_170555_593160_next37")
	other := filepath.Join(base, "storage")
	for _, dir := range []string{older, newer, other} {
		if err := os.MkdirAll(dir, 0o755); err != nil {
			t.Fatal(err)
		}
	}
	past := time.Now().Add(-time.Hour)
	if err := os.Chtimes(older, past, past); err != nil {
		t.Fatal(err)
	}

	s := New(root, logbus.New(10), nil)
	if got := s.LatestRunDir(); got != newer {
		t.Fatalf("LatestRunDir = %q，want %q", got, newer)
	}
}

// TestLatestRunDirNilSafe 覆盖既没有运行目录、runtime 也不存在的情况（首次使用）。
func TestLatestRunDirNilSafe(t *testing.T) {
	s := New(t.TempDir(), logbus.New(10), nil)
	if got := s.LatestRunDir(); got != "" {
		t.Fatalf("LatestRunDir = %q，want 空", got)
	}
	// 记下的目录已被删除时同样回退到空
	s.setRunDir(filepath.Join(t.TempDir(), "gone"))
	if got := s.LatestRunDir(); got != "" {
		t.Fatalf("目录不存在时应回退为空，got %q", got)
	}
}

// TestVerifyClientNilLogSafe 保证日志总线缺失时不会 panic（防御性）。
func TestVerifyClientNilLogSafe(t *testing.T) {
	s := New(t.TempDir(), nil, nil)
	s.verifyClient(ModeCompat, time.Now())
}

// TestStartClientMonitorRespectsSwitch 覆盖"开关关闭时绝不起监控"这条安全边界：
// 服务端常驻是既有行为，一个默认关闭的开关被误开就会让玩家莫名掉服务。
func TestStartClientMonitorRespectsSwitch(t *testing.T) {
	s := New(t.TempDir(), logbus.New(10), nil)

	// 默认（AutoStopOnClientExit=false）不起监控
	s.startClientMonitor()
	s.mu.Lock()
	started := s.monitorStarted
	s.mu.Unlock()
	if started {
		t.Fatal("开关关闭时不应启动客户端监控")
	}

	// 打开后启动，且重复调用只起一次
	s.AutoStopOnClientExit = true
	s.startClientMonitor()
	s.mu.Lock()
	first := s.watchCancel
	started = s.monitorStarted
	s.mu.Unlock()
	if !started || first == nil {
		t.Fatal("开关打开时应启动客户端监控")
	}
	s.startClientMonitor()
	s.mu.Lock()
	second := s.watchCancel
	s.mu.Unlock()
	if first != second {
		t.Fatal("一次会话只应有一个监控 goroutine")
	}
	s.cancelClientMonitor()
}

// TestCancelClientMonitorIsIdempotent 覆盖"反复开始/停止游戏"这一正常用法：
// 取消必须幂等，且要复位标记，否则第二次启动就没有监控了。
func TestCancelClientMonitorIsIdempotent(t *testing.T) {
	s := New(t.TempDir(), logbus.New(10), nil)
	s.AutoStopOnClientExit = true

	// 从未启动过：取消不应 panic
	s.cancelClientMonitor()

	s.startClientMonitor()
	s.cancelClientMonitor()
	s.mu.Lock()
	started, cancel := s.monitorStarted, s.watchCancel
	s.mu.Unlock()
	if started || cancel != nil {
		t.Fatalf("取消后应复位：started=%v cancel=%v", started, cancel)
	}
	// 再取消一次仍安全（可能被手动停止与自动停止同时触发）
	s.cancelClientMonitor()

	// 复位后可以重新启动（下一次「开始游戏」）
	s.startClientMonitor()
	s.mu.Lock()
	restarted := s.monitorStarted
	s.mu.Unlock()
	if !restarted {
		t.Fatal("取消复位后应能重新启动监控")
	}
	s.cancelClientMonitor()
}

// TestWatchClientExitStopsWhenClientGone 是核心用例：先让监控看到客户端"出现过"，
// 再让它"消失"，应触发自动停服并把阶段收敛到 idle。
//
// 通过注入状态函数与停服动作做隔离：不真的起进程、不真的停数据库（那是集成测试的事），
// 只验证判定逻辑与状态收敛。
func TestWatchClientExitStopsWhenClientGone(t *testing.T) {
	// 压到毫秒级，避免用例真的等上分钟
	restore := shrinkWatchTimings()
	defer restore()

	s := New(t.TempDir(), logbus.New(50), nil)
	s.AutoStopOnClientExit = true

	var (
		mu      sync.Mutex
		alive   = true
		stopped int
	)
	// 用可变开关模拟客户端进程的存在与消失：先 true（出现过），后 false（退出了）
	s.clientAlive = func() bool {
		mu.Lock()
		defer mu.Unlock()
		return alive
	}
	s.stopEnv = func() error {
		mu.Lock()
		defer mu.Unlock()
		stopped++
		return nil
	}
	// 监控只在"运行中"才动手，这里先把阶段摆到运行中
	s.set(PhaseRunning, "运行中")

	done := make(chan struct{})
	go func() {
		s.watchClientExit(make(chan struct{}))
		close(done)
	}()

	// 等监控看到客户端（seen=true）后再让它消失
	time.Sleep(watchPollInterval * 3)
	mu.Lock()
	alive = false
	mu.Unlock()

	select {
	case <-done:
	case <-time.After(10 * time.Second):
		t.Fatal("客户端退出后监控未在预期时间内结束")
	}

	mu.Lock()
	got := stopped
	mu.Unlock()
	if got != 1 {
		t.Fatalf("应恰好触发 1 次自动停服，实际 %d", got)
	}
	if phase, detail := s.Status(); phase != PhaseIdle {
		t.Fatalf("自动停服后阶段应为 idle，got %s（%s）", phase, detail)
	}
}

// TestWatchClientExitNeverSeenDoesNotStop 覆盖"客户端压根没起来"：
// 监控等不到它出现就应超时退出，绝不能把服务端停掉（那种情况由 verifyClient 给出结论）。
func TestWatchClientExitNeverSeenDoesNotStop(t *testing.T) {
	restore := shrinkWatchTimings()
	defer restore()
	watchGracePeriod = watchPollInterval * 4 // 让"一直没出现"的路径快速走完

	s := New(t.TempDir(), logbus.New(50), nil)
	s.AutoStopOnClientExit = true

	var (
		mu      sync.Mutex
		stopped int
	)
	s.clientAlive = func() bool { return false } // 始终没有客户端
	s.stopEnv = func() error {
		mu.Lock()
		defer mu.Unlock()
		stopped++
		return nil
	}
	s.set(PhaseRunning, "运行中")

	done := make(chan struct{})
	go func() {
		s.watchClientExit(make(chan struct{}))
		close(done)
	}()
	select {
	case <-done:
	case <-time.After(10 * time.Second):
		t.Fatal("客户端始终未出现时监控应超时退出")
	}

	mu.Lock()
	got := stopped
	mu.Unlock()
	if got != 0 {
		t.Fatalf("客户端从未出现时不应停服，实际触发 %d 次", got)
	}
	if phase, _ := s.Status(); phase != PhaseRunning {
		t.Fatalf("阶段不应被改动，got %s", phase)
	}
}

// TestWatchClientExitHonoursCancel 覆盖"玩家手动点停止游戏"：监控应被叫停，
// 不再自己去走一遍停服（否则会与手动停止并发执行）。
func TestWatchClientExitHonoursCancel(t *testing.T) {
	restore := shrinkWatchTimings()
	defer restore()

	s := New(t.TempDir(), logbus.New(50), nil)
	s.AutoStopOnClientExit = true

	var (
		mu      sync.Mutex
		stopped int
	)
	s.clientAlive = func() bool { return false }
	s.stopEnv = func() error {
		mu.Lock()
		defer mu.Unlock()
		stopped++
		return nil
	}
	s.set(PhaseRunning, "运行中")

	cancel := make(chan struct{})
	done := make(chan struct{})
	go func() {
		s.watchClientExit(cancel)
		close(done)
	}()
	close(cancel) // 模拟 stopFlow 的 cancelClientMonitor

	select {
	case <-done:
	case <-time.After(10 * time.Second):
		t.Fatal("取消后监控应立即退出")
	}
	mu.Lock()
	got := stopped
	mu.Unlock()
	if got != 0 {
		t.Fatalf("被取消的监控不应停服，实际触发 %d 次", got)
	}
}

// TestRefreshNotesMissingClientWhenAutostopOn 覆盖状态描述的可见性：
// 开了自动停服、服务端还在跑、但客户端已经不在了 —— 这时描述要说明"在等客户端退出检测"，
// 让玩家知道服务端为什么还没停。
func TestRefreshNotesMissingClientWhenAutostopOn(t *testing.T) {
	s := New(t.TempDir(), logbus.New(10), nil)
	s.AutoStopOnClientExit = true
	s.clientAlive = func() bool { return false }
	// 不做端口实测：Refresh 里 svc.Listening 会真连 7001。这里直接验证描述分支的行为契约：
	// 客户端不在 + 开关打开 ⇒ 描述应带上"已锁定客户端退出检测"。
	if got := s.clientGoneDetail(); !strings.Contains(got, "已锁定客户端退出检测") {
		t.Fatalf("描述应说明在等客户端退出检测，got %q", got)
	}
	// 开关关闭时不加这句（保持原描述）
	s.AutoStopOnClientExit = false
	if got := s.clientGoneDetail(); got != "" {
		t.Fatalf("开关关闭时不应改描述，got %q", got)
	}
}

// TestStopFlowReportsStillBusyPorts 覆盖停止流程的端口复核契约：
// 优化后（并发探测 + 先复核再兜底）**报错行为必须与优化前一致** ——
// 只要还有端口被占用，就必须返回明确的错误、列出端口号，不能因为改动而静默通过。
//
// 这里让 7001 真的被监听（svc.Listening 会连上它），并以"没有停止脚本、没有 local.json"
// 的最小环境跑 stopFlow：兜底路径无从下手，错误一定来自端口复核。
func TestStopFlowReportsStillBusyPorts(t *testing.T) {
	ln, err := net.Listen("tcp", "127.0.0.1:"+strconv.Itoa(gameGatewayPort))
	if err != nil {
		t.Skipf("本机 %d 已被占用或无法监听，跳过：%v", gameGatewayPort, err)
	}
	defer ln.Close()

	// 端口一直占着 = 生产里"真的没停下来"那一档：等满 10 秒预算没有意义，
	// 这里只把预算压到毫秒级。**断言一个字都没改**（仍要求返回"仍被占用"的错误）。
	shrinkStopPortWait(t, 40*time.Millisecond, 5*time.Millisecond)

	root := t.TempDir() // 空目录：既无编排 CLI，也无 local.json
	s := New(root, logbus.New(50), nil)

	err = s.stopFlow()
	if err == nil {
		t.Fatal("7001 仍在监听时 stopFlow 应返回错误")
	}
	if !strings.Contains(err.Error(), strconv.Itoa(gameGatewayPort)) {
		t.Fatalf("错误里应列出仍占用的端口号 %d，实际：%v", gameGatewayPort, err)
	}
	if !strings.Contains(err.Error(), "仍被占用") {
		t.Fatalf("错误文案应说明端口仍被占用，实际：%v", err)
	}
}

// shrinkStopPortWait 把"停止后等端口真正释放"的预算与轮询间隔压到毫秒级。
//
// 为什么要这个开关：Fix 2 之后，**端口一直占着**的现场要等满 stopPortWaitBudget（生产 10 秒）
// 才出结论 —— 测试里等它没有任何意义。用例的断言一个都没改，只是把预算压小。
func shrinkStopPortWait(t *testing.T, budget, interval time.Duration) {
	t.Helper()
	oldBudget, oldInterval := stopPortWaitBudget, stopPortPollInterval
	stopPortWaitBudget, stopPortPollInterval = budget, interval
	t.Cleanup(func() { stopPortWaitBudget, stopPortPollInterval = oldBudget, oldInterval })
}

// stubStopPortsListening 替换端口探测注入点，按给定时序回答"还在监听吗"：
// polls[i] 是第 i+1 次探测的结果，用完之后一律空闲。返回"一共探了几次"的读取函数。
//
// 用它才能确定性地造出"端口正在关闭中"这个瞬时现场，而不必真的去等一个进程退出。
func stubStopPortsListening(t *testing.T, polls ...bool) func() int {
	t.Helper()
	old := stopPortsListeningHook
	calls := 0
	stopPortsListeningHook = func(ports ...int) map[int]bool {
		busy := false
		if calls < len(polls) {
			busy = polls[calls]
		}
		calls++
		out := make(map[int]bool, len(ports))
		for _, p := range ports {
			out[p] = busy
		}
		return out
	}
	t.Cleanup(func() { stopPortsListeningHook = old })
	return func() int { return calls }
}

// stubStopPortsBusyForever 让端口探测一直回答"还占着"（预算用完都等不到释放的现场）。
func stubStopPortsBusyForever(t *testing.T) func() int {
	t.Helper()
	old := stopPortsListeningHook
	calls := 0
	stopPortsListeningHook = func(ports ...int) map[int]bool {
		calls++
		out := make(map[int]bool, len(ports))
		for _, p := range ports {
			out[p] = true
		}
		return out
	}
	t.Cleanup(func() { stopPortsListeningHook = old })
	return func() int { return calls }
}

// muteStopKillImages 把"并发强杀服务端镜像名"换成不碰进程的替身：
// 这样整条 stopFlow 都能在本机跑（包括端口复核的等待），又不会结束跑测试的机器上的真进程。
func muteStopKillImages(t *testing.T) *[]string {
	t.Helper()
	old := stopKillImagesHook
	hit := []string{}
	stopKillImagesHook = func(names ...string) []string { return hit }
	t.Cleanup(func() { stopKillImagesHook = old })
	return &hit
}

// TestStopFlowWaitsForGatewayPortToFree（Fix 2 主用例）：编排 stop 返回 1 之后进程还要几百
// 毫秒才退出，这个"正在关闭中"的窗口不该被报成一次故障。
//
// 2026-10-05 现场 21:08:55 就是它：界面打「Gateway    (7001):  ACTIVE (warning)」+
// 「停止后仍有端口被占用」，玩家几秒后点「开始游戏」又被同一个端口挡住。
// 期望：一直等到端口真的释放，收口为"环境已完全停止"，并且**不再**出现"仍有端口被占用"。
func TestStopFlowWaitsForGatewayPortToFree(t *testing.T) {
	muteStopKillImages(t)
	probes := stubStopPortsListening(t, true, true) // 前两轮还占着，第三轮起空闲
	shrinkStopPortWait(t, 2*time.Second, 5*time.Millisecond)

	log := logbus.New(50)
	s := New(t.TempDir(), log, nil) // 空目录：无编排 CLI，收尾全靠端口复核

	if err := s.stopFlow(); err != nil {
		t.Fatalf("端口在两轮之后释放，停止必须收口为成功，实际：%v", err)
	}
	if n := probes(); n < 3 {
		t.Fatalf("应一直探到端口空闲为止（至少 3 次），实际 %d 次", n)
	}
	texts := logTexts(log)
	assertLogContains(t, texts, "环境已完全停止")
	for _, text := range texts {
		if strings.Contains(text, "停止后仍有端口被占用") {
			t.Fatalf("端口已经释放，不该再报「停止后仍有端口被占用」：%v", texts)
		}
	}
}

// TestStopFlowReportsStillBusyAfterWaitBudget（Fix 2 的另一半）：预算用完端口还没释放时，
// 结论必须与今天**逐字一致**（PortBlockedError + "仍被占用"），绝不允许为了让玩家安心
// 就改口说停干净了。
func TestStopFlowReportsStillBusyAfterWaitBudget(t *testing.T) {
	muteStopKillImages(t)
	probes := stubStopPortsBusyForever(t) // 一直占着：一轮都不放
	shrinkStopPortWait(t, 40*time.Millisecond, 5*time.Millisecond)

	log := logbus.New(50)
	s := New(t.TempDir(), log, nil)

	err := s.stopFlow()
	if err == nil {
		t.Fatal("端口始终没释放时 stopFlow 必须如实报「仍被占用」")
	}
	var blocked *PortBlockedError
	if !errors.As(err, &blocked) {
		t.Fatalf("结论应是 PortBlockedError（界面据它弹「强制清理」确认框），实际 %T：%v", err, err)
	}
	if !strings.Contains(err.Error(), "仍被占用") || !strings.Contains(err.Error(), strconv.Itoa(gameGatewayPort)) {
		t.Fatalf("文案应说明端口 %d 仍被占用，实际：%v", gameGatewayPort, err)
	}
	if n := probes(); n < 2 {
		t.Fatalf("预算内应反复探测（不是探一次就下结论），实际 %d 次", n)
	}
	texts := logTexts(log)
	assertLogContains(t, texts, "停止后仍有端口被占用")
	for _, text := range texts {
		if strings.Contains(text, "环境已完全停止") {
			t.Fatalf("端口还占着时绝不能打「环境已完全停止」：%v", texts)
		}
	}
}

// TestStopFlowNoErrorWhenAllPortsFree 覆盖正常路径：网关端口空闲时 stopFlow 应成功
//（存档是内置 SQLite 的一个库文件，没有数据库端口要复核）。
func TestStopFlowNoErrorWhenAllPortsFree(t *testing.T) {
	if svc.Listening(gameGatewayPort) {
		t.Skipf("端口 %d 已被占用（本机有环境在跑），跳过", gameGatewayPort)
	}
	root := t.TempDir() // 无编排 CLI、无 local.json
	s := New(root, logbus.New(50), nil)

	start := time.Now()
	if err := s.stopFlow(); err != nil {
		t.Fatalf("端口空闲时 stopFlow 不应报错，实际：%v", err)
	}
	// 串行探测一个关闭的端口要等满 300ms 超时；并发实现应当远低于此。
	// 阈值放宽到 800ms，避免抖动误报，但足以挡住"退回串行"的回归。
	if elapsed := time.Since(start); elapsed > 800*time.Millisecond {
		t.Fatalf("端口复核应并发执行，实际耗时 %v（疑似退回串行探测）", elapsed)
	}
}

// TestStopFlowCancelsMonitor 覆盖"停止流程会叫停客户端监控"：
// 否则监控会在手动停止之后再走一遍停服流程。
func TestStopFlowCancelsMonitor(t *testing.T) {
	if svc.Listening(gameGatewayPort) {
		t.Skipf("端口 %d 已被占用，跳过", gameGatewayPort)
	}
	root := t.TempDir()
	s := New(root, logbus.New(20), nil)
	s.AutoStopOnClientExit = true
	s.clientAlive = func() bool { return false }

	s.startClientMonitor()
	s.mu.Lock()
	started := s.monitorStarted
	s.mu.Unlock()
	if !started {
		t.Fatal("前置条件：监控应已启动")
	}

	_ = s.stopFlow()

	s.mu.Lock()
	stillStarted, cancel := s.monitorStarted, s.watchCancel
	s.mu.Unlock()
	if stillStarted || cancel != nil {
		t.Fatalf("stopFlow 后监控应已叫停并复位：started=%v cancel=%v", stillStarted, cancel)
	}
}

// shrinkWatchTimings 把监控时序压到毫秒级并把相关状态函数复位，返回恢复函数。
func shrinkWatchTimings() func() {
	oldInterval, oldGrace, oldGap := watchPollInterval, watchGracePeriod, autostopGap
	oldStep, oldWindow, oldHold := watchPIDProbeStep, watchPIDProbeWindow, watchSafeHold
	watchPollInterval = 5 * time.Millisecond
	watchGracePeriod = 200 * time.Millisecond
	autostopGap = 20 * time.Millisecond
	watchPIDProbeStep = 5 * time.Millisecond
	watchPIDProbeWindow = 20 * time.Millisecond
	watchSafeHold = 0
	return func() {
		watchPollInterval, watchGracePeriod, autostopGap = oldInterval, oldGrace, oldGap
		watchPIDProbeStep, watchPIDProbeWindow, watchSafeHold = oldStep, oldWindow, oldHold
	}
}

// 说明：这里原有 TestServerSupportsServerOnly —— 判断服务端脚本认不认 --server-only，
// 据此决定要不要退回带 probe 的调试档。2026-10-05 业主决策"没有 python、不要有回退路线了"
// 之后整条判定被删除：只有 Go 编排一条路，--server-only 是 launch 的既有能力，
// 缺 CLI / 版本过旧由 runLauncher 直接报错（见 orchestrator_test.go 的三个 RunLauncher 用例）。
//
// 这里原有 clientPayload / launchClientDirect 那三条用例（合成参数逐字符一致、未配置客户端
// 目录时快速报错、盘上没有 DFO.exe 时报错）。2026-10-05 默认档改为走服务端编排的**完整链路**
// 之后，启动器不再自己拉客户端：clientPayload 与 launchClientDirect 整体删除，用例随之删除
// （"compat 档不再调用启动器直启路径"由 TestStartFlowCompatUsesFullChainOrchestration 钉住）。
