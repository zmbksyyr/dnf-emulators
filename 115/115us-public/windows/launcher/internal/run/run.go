// Package run 负责游戏会话的启动/停止编排与状态机（设计文档 §7.2、§7.3）。
//
// 分工（§10 混合模式）：存档是内置 SQLite 的一个库文件 —— 没有存储服务要起停
//（业主 2026-10-05 决策「彻底移除 pgsql 支持」），启动器只负责把 local.json 写实；
// 游戏会话（服务端 + probe + 客户端）交给服务端自带的 Go 编排程序
// （server/work/dfo-lan/bin/dfolauncher 的 launch/stop 子命令）。
//
// **只有这一条路**（2026-10-05 业主决策："最小预装环境、不需要外部依赖、没有 python、
// 不要有回退路线了"）：找不到 CLI、或该版本不支持 launch / stop 子命令时**直接报错**并指向
// 更新入口，不再退回任何 Python 脚本 —— 那会让"这台机器到底需不需要 Python"变得不可知。
// channel_probe 逻辑不在本包复制。
package run

import (
	"context"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"time"

	"dfolauncher/internal/config"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/modtool"
	"dfolauncher/internal/proc"
	"dfolauncher/internal/serverbuild"
	"dfolauncher/internal/svc"
)

// 启动档位。
const (
	// ModeInteractive 是**调试档**：走完整链路（dfolauncher launch 的 interactive 档）
	// → probe.exe。probe 会安装 WFP 回环网络隔离并按 breakpoints.txt
	// 记录协议要点，供本地开发/排查使用；但它在某些机器上会静默失败（连 client.log 都不写），
	// 所以**不再是默认档**。
	ModeInteractive = "interactive"
	// ModeServerOnly 只启动服务端（游戏客户端由玩家自行启动）。
	ModeServerOnly = "server-only"
	// ModeCompat 是**默认档**（「开始游戏」走的就是它）：与整合包里的路线入口脚本
	// （scripts\启动游戏-SQLite.cmd）**完全同一条路** ——
	// 调服务端的 Go 编排 CLI（`dfolauncher launch --root <包根>`，不带 --server-only），
	// 由编排程序自己起网关、自己拉起客户端、自己安装 WFP 回环隔离。
	//
	// 为什么不再"启动器自己 exec 一遍 DFO.exe"（2026-10-05 之前的实现）：那样等于启动器
	// 手里有第二份"拉客户端"的实现（自己拼合成参数、自己看护进程），业主真机上客户端被
	// 拉起后秒退、界面还卡在等待里；而编排程序这条路是业主实测能正常启动的那条。
	ModeCompat = "compat"
)

const (
	// gameGatewayPort 是频道服务端口（客户端与 probe 都连它）。
	gameGatewayPort = 7001
	// clientExeName 是游戏客户端程序名。
	clientExeName = "DFO.exe"
)

// serverImageNames 是停服时需要清掉的服务端/probe 系列镜像名。
//
// 与停止编排（dfolauncher stop）要清理的目标列表**逐项对齐**（那是既有清理契约）：
// 这里提前并发处理是为了消掉编排程序里逐项 taskkill 的串行等待（详见 stopFlow）。
// 编排程序自己也会做同样的清理，所以这里最坏只是少优化一项，不会漏杀。
var serverImageNames = []string{
	"wireprobe-pvf.exe",
	"wireprobe-dungeon39.exe",
	"wireprobe-handoff-source.exe",
	"wireprobe.exe",
	"wireprobe-character.exe",
	"probe.exe",
	"probe-rebuilt.exe",
}

// stopScriptTimeout 是停止编排（dfolauncher stop）的执行上限。
//
// 没有它就等于把"能停下来"寄托在编排程序永不挂死上：CombinedOutput 会等到它以及所有继承了
// 它 stdout 管道的进程退出，一旦挂住，阶段永远停在 stopping，Stop/Start/关窗口全部卡死。
const stopScriptTimeout = 90 * time.Second

// sessionLaunchTimeout 是会话编排（dfolauncher launch）的执行上限。
//
// 下面错误文案里的「180 秒」必须与它保持一致。
const sessionLaunchTimeout = 180 * time.Second

// 汉化注入通道的环境变量键（2026-10-05「把汉化接回完整链路」）。
//
// 客户端现在由服务端编排程序拉起，启动器手里没有那个进程 —— 所以"要注入 localization.dll"
// 这件事只能**交给编排程序去做**：把下面两个路径交给它，它就会改走汉化启动宿主
// （`localization-host.exe <DFO.exe> <localization.dll> <payload>`），宿主自己起客户端、
// 注入 dll，并把 `READY <游戏客户端 pid>` 写到 stdout（与 modtool.StartClient 同一份协议）。
//
// 为什么用环境变量而不是命令行开关：编排程序的 argv 与 client.log / run.json / probe.json
// 都是钉住的既有契约，多一个开关就要动两个仓库的参数解析与版本对齐；环境变量是它本来就继承的
// 通道（Session.Env 已经这么用），对既有契约零影响。
//
// 键名必须与服务端 internal/launcher/clientrun.go 里的两个常量逐字一致。
const (
	// clientWrapperEnvKey 是汉化启动宿主（localization-host.exe）的绝对路径。
	clientWrapperEnvKey = "DFO_CLIENT_WRAPPER"
	// clientWrapperDLLEnvKey 是要注入客户端的汉化 dll 的绝对路径。
	clientWrapperDLLEnvKey = "DFO_CLIENT_WRAPPER_DLL"
)

// localizationEnsureTimeout 是"启动时补齐汉化资源"的上限（资源包约 66 MB 的有界预算）。
//
// 正常路径上用不到它：启用汉化时资源已经下好并解压过，localizationWrapperEnv 只做几次
// stat + 哈希。它是"资源包被删 / 客户端目录被搬到别的机器 / 上次解压不完整"这类补齐路径的
// 兜底 —— 只有给得出上限，这一步才敢放在启动流程里（业主抱怨过的"界面卡住"里，就有一份是
// 无上限等待）。超时不是失败结论：下面的报错会把玩家指向「MOD 工具」页重新启用汉化。
const localizationEnsureTimeout = 10 * time.Minute

// 「客户端退出后自动停服」的时序参数。都抽成变量，测试里可以压到毫秒级。
var (
	// watchPollInterval 是"还没锁定到客户端 PID"时的进程名轮询间隔。
	//
	// 为什么只是退路：轮询的响应时间由间隔决定。2026-06 起主路径已换成
	// **内核级等待**（proc.ExitWaiter / WaitForSingleObject，见 watchClientExit），
	// 进程一退出内核立刻唤醒，延迟只有调度开销（毫秒级）。只有拿不到客户端 PID
	// （客户端不是启动器直接拉起的、且探测时机没赶上）时才会退回这里。
	watchPollInterval = 300 * time.Millisecond
	// watchGracePeriod 是"确认客户端真的来过"的上限：启动器拉起客户端后到进程出现
	// 有一段延迟（客户端要加载 Script.pvf / sk.dat），必须等它**出现过**才开始判定
	// "退出"。否则会在客户端还没起来的瞬间就误判成"已退出"并把服务端停掉。
	watchGracePeriod = 3 * time.Minute
	// autostopGap 只在**进程名探测路径**上使用，是判定"客户端已退出"时要求连续观察到的
	// 进程消失时长（内核等待路径不需要：句柄一旦 signaled 就是确定性的退出事实）。
	//
	// 依据：客户端会派生 CEF.exe / BlackCipher64.aes，进程快照里 DFO.exe 消失可能是
	// 主进程刚交接、也可能是取样失败；连续几轮都没有才算退出。
	autostopGap = 1200 * time.Millisecond
	// watchPIDProbeStep 是"探测客户端 PID"的轮询步长，只在前 60 秒内跑，
	// 拿到 PID 后立刻转内核等待，因此这个值对玩家体验影响很小。
	watchPIDProbeStep = 120 * time.Millisecond
	// watchPIDProbeWindow 是 PID 探测的总时长上限：超过它就接受"探测不到"，
	// 老老实实走进程名轮询。设成 60 秒是因为客户端冷启动（加载 Script.pvf、
	// 反作弊初始化）在这台机器上实测约 10~30 秒，60 秒足够宽裕。
	watchPIDProbeWindow = 60 * time.Second
	// watchSafeHold 是"已确认客户端退出、但仍要再等一小段"的兜底时长。
	//
	// 为什么还需要它：内核等待被唤醒后，客户端可能正处于"派生 CEF 等子进程"的收尾
	// 阶段，子进程（CEF.exe / BlackCipher）还没有真正结束。停服流程会先结束整棵客户端
	// 进程树（proc.KillTree），留出这一小段可以让树结构稳定下来，避免"停完又冒出子进程"
	// 的残留。取 150ms —— 远小于原来的 1.2 秒确认窗，几乎不改变"一关就停"的手感。
	watchSafeHold = 150 * time.Millisecond
	// pidWaitSlice 是内核等待的单次等待长度。取值只需覆盖"取回控制权响应取消"的粒度，
	// 真正决定响应速度的是内核事件本身，因此这个值对停服延迟几乎没有影响。
	pidWaitSlice = 200 * time.Millisecond
)

// 「停止后等端口真正释放」的时序参数（Fix 2）。
//
// 为什么要等（2026-10-05 现场日志 21:08:55）：编排 stop 返回 1 之后进程正在退出，端口却还
// 监听着；旧代码只复测一次（间隔不到一秒）就报"停止后仍有端口被占用"、界面停在 warning，
// 玩家几秒后点「开始游戏」又被同一个端口挡住 —— 同一次停止被当成两件故障。
// 取值：预算 10 秒（编排程序自己等网关退出的上限就在秒级，超过它还没释放就不是"正在关闭中"，
// 那时必须如实报"仍被占用"），间隔 250ms（足够密，且对被打断的探针没有压力）。
//
// 抽成变量是为了单测：用例按毫秒级造"占着 → 空闲"的时序，不必真的等 10 秒。
var (
	stopPortWaitBudget   = 10 * time.Second
	stopPortPollInterval = 250 * time.Millisecond
)

// stopPortsListeningHook 是"哪些端口还在监听"的注入点（默认走 svc.ListeningAll；
// 停服末尾的端口复核与这里的等待共用同一个事实源）。
var stopPortsListeningHook = func(ports ...int) map[int]bool { return svc.ListeningAll(ports...) }

// stopKillImagesHook 是"停止时并发强杀服务端镜像名"的注入点（默认走 proc.KillByNames）。
//
// 抽成变量只为让单测能**完整**跑一遍 stopFlow（Fix 2 的等待与收口报文只有把整条停止流程
// 跑完才验证得到）而不真的去结束本机进程 —— stopFlow 里其余动作对本机都是只读的
// （客户端 PID 未锁定时不会 KillTree，编排 CLI 在临时目录里不存在）。
var stopKillImagesHook = proc.KillByNames

// Phase 是会话阶段。
type Phase string

const (
	PhaseIdle     Phase = "idle"
	PhaseStarting Phase = "starting"
	PhaseRunning  Phase = "running"
	PhaseStopping Phase = "stopping"
	PhaseError    Phase = "error"
)

// Session 管理一次游戏会话的生命周期。
type Session struct {
	// SourceBuild forwards --source-build to the entry point, which then runs the
	// source candidate instead of the accepted bin\wireprobe-pvf.exe. Without it a
	// freshly built candidate is never the program that actually runs.
	SourceBuild bool
	Root        string
	Log         *logbus.Bus

	mu     sync.Mutex
	phase  Phase
	detail string
	// runDir 是编排程序报告的本次运行目录（其 "Logs: <路径>" 输出），
	// 用于启动后核实客户端是否真的起来、以及导出诊断包。
	runDir string
	// clientPID 是监控线程探测到的游戏客户端 PID（0 = 还没锁定）。它是"关闭游戏后自动停服"
	// 走内核级等待（proc.ExitWaiter）的前提：拿不到就退回进程名轮询。
	// 客户端现在一律由会话编排程序拉起（见 ModeCompat），所以这个值只能靠探测得到。
	clientPID int

	// AutoStopOnClientExit 控制"关闭游戏客户端后自动停止服务端环境"（可选，须在 Start
	// 之前赋值）。默认 false —— 服务端常驻是现有行为，不能让老玩家莫名其妙地掉服务。
	AutoStopOnClientExit bool

	// watchCancel 用于在手动停止会话时叫停客户端监控（见 stopFlow）。monitorStarted
	// 保证一次会话只起一个监控 goroutine。
	watchCancel    chan struct{}
	monitorStarted bool

	// clientFromOrchestrator 记录"本次会话的客户端是会话编排程序拉起来的"（完整链路，含默认档）。
	// 这类客户端是 dfolauncher 那个 Job 里的子进程，启动器手里通常没有它的 PID（PID 要等监控
	// 探测到），停止时得按进程名兜一次底；而「仅启动服务端」档的客户端是玩家自己开的，
	// 绝不能被我们结束掉。
	clientFromOrchestrator bool

	// clientPIDProbeCancel 用于会话结束/手动停止时叫停"锁定客户端 PID"的探测。
	clientPIDProbeCancel chan struct{}

	// startEpoch 是"本次启动"的代号。Stop/StopBlocking 会让它自增（作废在飞的启动流程），
	// 在飞的 startFlow 在关键点比对代号，发现已作废就放弃：不再拉起客户端、也不把阶段改回 running。
	startEpoch uint64

	// clientAlive 报告客户端是否仍在运行；stopEnv 执行一次真正的停服。
	// 两者默认分别走 proc.FindByName 与 stopFlow，抽成字段只为让监控的判定逻辑
	// 可被单测隔离验证（否则每个用例都得真起进程、真停数据库）。
	clientAlive func() bool
	stopEnv     func() error

	// Alert 是给玩家的即时提醒（可选，须在 Start 之前赋值）：
	// 用于"客户端根本没起来"这类必须立刻看见、不能只躺在日志里的结论。
	Alert func(text string)

	// Env 是额外注入给会话编排的环境变量（形如 "K=V"，可选，须在 Start 之前赋值）。
	// 编排程序按继承语义原样交给服务端与客户端，所以在这里设置即可覆盖整条链路。
	// 当前用于游戏模式（DFO_ODYSSEY_MODE）、自动拾取（DFO_AUTO_PICKUP）与
	// Lua 规则脚本目录（DFO_REWARD_SCRIPTS_DIR=<启动器根>/mods，见 modkit.RewardScriptsEnv）。
	Env []string

	// PortBlocked 是"停止之后端口仍被占用"的出口（可选，须在 Start 之前赋值）。
	//
	// 为什么是回调而不是直接 import internal/portguard：check 包 import 了本包，而 portguard
	// import 了 check 用的那两个常量所在的口径 —— 直接依赖会成环。这里只声明"给我一份能进 JSON 的
	// 结论"，具体是谁占着、该不该杀由调用方（cmd/launcher）决定。
	PortBlocked func() (report any, summary, hint string)

	emit func(phase Phase, detail string)
}

// New 创建会话。
func New(root string, log *logbus.Bus, emit func(Phase, string)) *Session {
	return &Session{Root: root, Log: log, phase: PhaseIdle, detail: "未运行", emit: emit}
}

// Status 返回当前阶段与描述。
func (s *Session) Status() (Phase, string) {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.phase, s.detail
}

func (s *Session) set(phase Phase, detail string) {
	s.mu.Lock()
	s.phase = phase
	s.detail = detail
	emit := s.emit
	s.mu.Unlock()
	if emit != nil {
		emit(phase, detail)
	}
}

// Start 异步启动会话；mode ∈ {compat（默认档）, interactive（调试档）, server-only}。
func (s *Session) Start(mode string) error {
	s.mu.Lock()
	// 在锁内快照额外环境变量：它由调用方在 Start 之前赋值，之后可能被下一次启动改写。
	env := append([]string(nil), s.Env...)
	// 占用判定与"置为 starting"必须在同一个加锁区间里完成：以前是先读阶段、解锁，
	// 再在 goroutine 里置 starting —— 两个并发 Start（双击、或"开始游戏"撞上"仅启动服务端"）
	// 都能通过检查，于是两份完整流程同时跑（双份存档落盘 / 双份会话编排 / 双份客户端），
	// 也是两个并发启动同时给"客户端确认活着"发通知的触发条件（2026-10-04 审计发现）。
	if s.phase == PhaseStarting || s.phase == PhaseStopping {
		phase := s.phase
		s.mu.Unlock()
		return fmt.Errorf("已有任务进行中（%s）", phase)
	}
	s.phase = PhaseStarting
	s.detail = "准备启动"
	s.startEpoch++ // 新一次启动：旧代号全部作废
	epoch := s.startEpoch
	emit := s.emit
	s.mu.Unlock()
	if emit != nil {
		emit(PhaseStarting, "准备启动")
	}
	go func() {
		// 客户端监控必须在 startFlow **之前**起：会话编排要先把网关拉起来、再去拉起客户端，
		// 而监控从"开始启动"那一刻就得盯着（否则会漏掉"客户端起来了又秒退"这种现场）。
		// 监控只看 DFO.exe，与档位无关，放在这里两种档位都能覆盖。
		if mode != ModeServerOnly {
			s.startClientMonitor()
		}
		if s.staleSince(epoch) {
			s.Log.Info("本次启动已被「停止游戏」取消，不再继续") // Log 可能为 nil
			return
		}
		if err := s.startFlow(mode, env); err != nil {
			if s.Log != nil {
				s.Log.Error("启动失败：%v", err)
			}
			// 失败必须把监控一并收掉：否则 monitorStarted 留在 true，下一次启动不会再起监控，
			// 「关闭游戏后自动停服」就永久失效了（审计里用注入的计时复现过）。
			s.cancelClientMonitor()
			// 状态栏/界面文案必须自带编排程序打印的原因（见 failedStatusText）：
			// 2026-10-05 玩家真机上这里只有"exit status 1"，玩家与我们都没有线索。
			s.set(PhaseError, failedStatusText(err))
			return
		}
		if s.staleSince(epoch) {
			// 启动过程中玩家点了停止：阶段已经被 stopFlow 收敛成 idle，这里不能再改回 running
			if s.Log != nil {
				s.Log.Warn("启动流程完成时环境已被停止，不再把状态标成运行中")
			}
			return
		}
		label := "运行中"
		switch mode {
		case ModeServerOnly:
			label = "服务端运行中"
		case ModeCompat:
			label = "运行中（兼容模式）"
		}
		s.set(PhaseRunning, label)
	}()
	return nil
}

// staleSince 报告"当前会话的启动代号是否已经不是 epoch"（即这次启动已被停止/新启动作废）。
func (s *Session) staleSince(epoch uint64) bool {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.startEpoch != epoch
}

// currentEpoch 返回当前启动代号（startFlow 内部用它判断是否该放弃）。
func (s *Session) currentEpoch() uint64 {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.startEpoch
}

// startClientMonitor 按需启动"客户端退出 → 自动停服"的监控 goroutine。
//
// 只在 AutoStopOnClientExit 打开时启动；一次会话只起一个（monitorStarted 去重），
// 会话结束时由 stopFlow 通过 watchCancel 叫停。
func (s *Session) startClientMonitor() {
	s.mu.Lock()
	if !s.AutoStopOnClientExit || s.monitorStarted {
		s.mu.Unlock()
		return
	}
	s.monitorStarted = true
	cancel := make(chan struct{})
	s.watchCancel = cancel
	s.mu.Unlock()
	go func() {
		// 监控结束时（正常自动停服、或宽限期内客户端始终没出现而放弃）复位 monitorStarted：
		// 否则下一次「开始游戏」不会再起监控，"关闭游戏后自动停服"就永久失效了。
		defer s.cancelClientMonitor()
		s.watchClientExit(cancel)
	}()
}

// watchClientExit 等待 DFO.exe 退出；确认退出后自动停止整个环境。
//
// 两条路径，按能不能锁定客户端 PID 分流：
//
//	A. 内核等待（快路径，默认走这条）
//	   对客户端进程句柄做 WaitForSingleObject（proc.ExitWaiter）。进程一结束内核**立刻**
//	   唤醒本 goroutine，延迟只有调度开销（毫秒级），玩家感觉就是"一关游戏服务端就开始停"。
//	   原先的轮询方案至少要等 watchPollInterval + autostopGap ≈ 1.5 秒，这是玩家反馈的
//	   "关掉以后要等两秒"的来源。
//
//	B. 进程名轮询（退路）
//	   探测不到 PID 时（客户端在编排程序的 Job 里、或探测窗口没赶上），退回轮询
//	   FindByName(DFO.exe)，判定条件与旧实现一致（先见后判 + 连续消失 autostopGap）。
//
// 防误停的三条规则对两条路径都适用：
//  1. 必须**先确认客户端出现过**（watchGracePeriod 内）。启动器拉起客户端到进程可见有
//     延迟，若一上来就按"没有进程"处理，会在启动瞬间把服务端停掉；
//  2. 退出判定要求"确定性的消失"：内核路径由 signaled 事件保证，轮询路径要求连续消失
//     autostopGap；两者之后都再等一个短的 watchSafeHold，让客户端进程树收尾；
//  3. 只在自己仍是"运行中"时动手：手动停止、启动失败、阶段已变的情况下都不重复停。
func (s *Session) watchClientExit(cancel chan struct{}) {
	// 上一次会话留下的 PID 还在时（客户端自己退出、没走到 takeClientPID 清理）直接进内核等待：
	// 句柄已经拿不到，watchByPID 会退回"先见后判"的进程名轮询，不会误判。
	// 正常情形下这里没有 PID，交给下面的探测去锁定（客户端由编排程序拉起，PID 只能探测）。
	pidCh := make(chan int, 1)
	if pid := s.clientPIDForWatch(); pid > 0 {
		pidCh <- pid
	} else {
		probeCancel := s.beginPIDProbe()
		go s.probeClientPID(probeCancel, pidCh)
	}

	poller := time.NewTicker(watchPollInterval)
	defer poller.Stop()
	probeTicker := time.NewTicker(watchPIDProbeStep)
	defer probeTicker.Stop()
	probeDeadline := time.Now().Add(watchPIDProbeWindow)

	seen := false
	var missingSince time.Time
	deadline := time.Now().Add(watchGracePeriod)

	for {
		select {
		case <-cancel:
			return
		case pid := <-pidCh:
			// 拿到 PID：转内核等待。此后的判定全部由句柄状态驱动。
			s.markPIDSeen(pid)
			s.watchByPID(cancel, pid)
			return
		case <-poller.C:
			// 主判定节拍。返回 true 表示监控已做出结论（自动停服完成，或确认"客户端
			// 压根没起来"），这时必须退出，否则会一直挂着一个空转的 goroutine。
			if s.watchByName(cancel, &seen, &missingSince, deadline) {
				return
			}
		case <-probeTicker.C:
			// 探测窗口内提高判定频率，让"没锁定到 PID 的退路"也能在 1 秒内响应；
			// 窗口一过就停掉这个节拍，改由 poller 单独驱动。
			if time.Now().After(probeDeadline) {
				probeTicker.Stop()
				continue
			}
			if s.watchByName(cancel, &seen, &missingSince, deadline) {
				return
			}
		}
	}
}

// watchByPID 对具体 PID 做内核级等待，被唤醒后走自动停服。
//
// 语义提醒：句柄在打开那一刻固定，因此**不感知客户端重启**。这对本场景是优点
// ——玩家退到选角界面重开游戏时，DFO.exe 会短暂消失又出现，我们判断的仍是"启动器
// 拉起的那一个"；若它真的退出了，就该停服。客户端整体重启需要玩家重新点「开始游戏」。
func (s *Session) watchByPID(cancel chan struct{}, pid int) {
	waiter := proc.NewExitWaiter(pid)
	defer waiter.Close()
	if waiter.AlreadyGone() {
		// 拿不到句柄：可能已经退出，也可能权限不足。**不能直接停服**，退回进程名轮询复核。
		// seen 从 false 起步（不是 true）：调用方可能还没来得及确认客户端出现过，
		// 直接当"见过"会在客户端启动瞬间就误判退出。
		seen := false
		var missingSince time.Time
		deadline := time.Now().Add(watchGracePeriod)
		tick := time.NewTicker(watchPollInterval)
		defer tick.Stop()
		for {
			select {
			case <-cancel:
				return
			case <-tick.C:
				if s.watchByName(cancel, &seen, &missingSince, deadline) {
					return
				}
			}
		}
	}
	if s.Log != nil {
		s.Log.Info("客户端监控已启用（内核等待，PID %d）：关闭游戏后会立即停止服务端", pid)
	}
	for {
		select {
		case <-cancel:
			return
		default:
		}
		// 这段等待只是"取回控制权"的节拍：真正被唤醒靠内核事件，进程退出后**首次**
		// 等待就会立刻返回（最坏多等这一次节拍，实测通常 0~15ms）。
		if waiter.Wait(pidWaitSlice) {
			s.onClientGone(fmt.Sprintf("客户端进程已退出（PID %d）", pid))
			return
		}
	}
}

// watchByName 是退路：轮询进程名，按"先见后判 + 连续消失"判定退出。
// seen / missingSince / deadline 由调用方持有，因此两条路径可以平滑切换。
//
// 返回值表示"监控已经做出结论、调用方应结束"：要么刚刚自动停服完成，要么确认
// 客户端在 watchGracePeriod 内始终没出现（此时不该动服务端，监控就此收工）。
func (s *Session) watchByName(cancel chan struct{}, seen *bool, missingSince *time.Time, deadline time.Time) bool {
	alive := s.clientRunning()
	if alive {
		*seen = true
		*missingSince = time.Time{}
		return false
	}
	if !*seen {
		if time.Now().After(deadline) {
			if s.Log != nil {
				s.Log.Info("客户端在 %s 内始终未出现，已关闭「退出后自动停服」监控（%s 未拉起时不该动服务端）",
					watchGracePeriod, clientExeName)
			}
			return true
		}
		return false
	}
	if missingSince.IsZero() {
		*missingSince = time.Now()
		return false
	}
	if time.Since(*missingSince) < autostopGap {
		return false
	}
	s.onClientGone("客户端进程已退出（进程名探测）")
	return true
}

// onClientGone 是"客户端确认退出"的唯一收口：复核阶段 → 短暂让位 → 停服。
// 两条监控路径都汇聚到这里，保证判定与动作只有一处实现。
func (s *Session) onClientGone(reason string) {
	// 退出事件已确定，先留一小段时间让客户端进程树（CEF / 反作弊）收尾，
	// 避免停服过程中树结构还在变化。
	if watchSafeHold > 0 {
		time.Sleep(watchSafeHold)
	}

	// 复核会话状态，避免与手动停止 / 启动失败撞车（客户端可能是在我们停服的过程中退出的）。
	s.mu.Lock()
	phase := s.phase
	s.mu.Unlock()
	if phase != PhaseRunning {
		if s.Log != nil {
			s.Log.Info("%s，但环境当前不是「运行中」（%s），不再自动停服", reason, phase)
		}
		return
	}

	if s.Log != nil {
		s.Log.OK("检测到%s，正在自动停止服务端环境…", reason)
	}
	if s.Alert != nil {
		s.Alert("已检测到游戏关闭，正在自动停止服务端环境…")
	}
	s.set(PhaseStopping, "客户端已退出，正在自动停止")
	if err := s.stopEnvironment(); err != nil {
		if s.Log != nil {
			s.Log.Error("自动停止未完全成功：%v", err)
		}
		s.set(PhaseError, firstLine(err.Error()))
		return
	}
	if s.Log != nil {
		s.Log.OK("环境已自动停止（客户端已关闭）")
	}
	s.set(PhaseIdle, "未运行（游戏已关闭）")
}

// beginPIDProbe 准备一次客户端 PID 探测，返回可用于叫停探测的 channel。
func (s *Session) beginPIDProbe() chan struct{} {
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.clientPIDProbeCancel == nil {
		s.clientPIDProbeCancel = make(chan struct{})
	}
	return s.clientPIDProbeCancel
}

// clientPIDForWatch 返回可供内核等待的客户端 PID；0 表示还没有。
func (s *Session) clientPIDForWatch() int {
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.clientPID > 0 {
		return s.clientPID
	}
	return 0
}

// markPIDSeen 记下"内核等待已经用上了 PID"（也是停服时结束客户端进程树要用的那个 PID）。
func (s *Session) markPIDSeen(pid int) {
	s.mu.Lock()
	s.clientPID = pid
	s.mu.Unlock()
}

// setClientFromOrchestrator 记下"本次会话的客户端归会话编排程序管"（见字段说明）。
func (s *Session) setClientFromOrchestrator(owned bool) {
	s.mu.Lock()
	s.clientFromOrchestrator = owned
	s.mu.Unlock()
}

// probeClientPID 持续尝试锁定客户端 PID，锁定后写入 out（不阻塞本 goroutine 的退出）。
//
// 手法很直接：起监控时先看一眼进程表，之后按 watchPIDProbeStep 复看，直到
// watchPIDProbeWindow 到期。之所以值得花这最多 60 秒：一旦锁定，关游戏后的停服延迟
// 就从"轮询间隔 + 确认窗"（约 1.5 秒）降到内核唤醒（毫秒级）。
//
// 客户端现在一律由会话编排程序拉起（见 ModeCompat），所以这轮探测**是 PID 的唯一来源**；
// 锁不到就按既有退路走进程名轮询（停服响应约 1 秒），"关闭游戏后自动停服"不会因此失效。
func (s *Session) probeClientPID(cancel chan struct{}, out chan<- int) {
	// 单测注入了假客户端判断（clientAlive）时不做真实探测：真实 FindByName 找不到
	// 假客户端，探测注定失败；更糟的是机器上若恰好有同名进程，会锁定一个与测试无关的
	// PID 并让内核等待永远阻塞。此时直接返回，让调用方走进程名轮询路径。
	if s.clientAliveInjected() {
		return
	}

	timer := time.NewTimer(watchPIDProbeWindow)
	defer timer.Stop()
	tick := time.NewTicker(watchPIDProbeStep)
	defer tick.Stop()

	try := func() bool {
		pids := proc.FindByName(clientExeName)
		if len(pids) == 0 {
			return false
		}
		select {
		case out <- pids[0]:
		default:
		}
		return true
	}
	if try() {
		return
	}
	for {
		select {
		case <-cancel:
			return
		case <-timer.C:
			if s.Log != nil {
				s.Log.Info("未能锁定 %s 的进程号，本次改用进程名轮询（停服响应约 1 秒）", clientExeName)
			}
			return
		case <-tick.C:
			if try() {
				return
			}
		}
	}
}

// cancelPIDProbe 叫停 PID 探测（幂等）。
func (s *Session) cancelPIDProbe() {
	s.mu.Lock()
	cancel := s.clientPIDProbeCancel
	s.clientPIDProbeCancel = nil
	s.mu.Unlock()
	if cancel != nil {
		close(cancel)
	}
}

// Stop 异步停止会话。
func (s *Session) Stop() error {
	s.mu.Lock()
	busy := s.phase == PhaseStopping
	// 停止会让在飞的启动流程作废：否则"点开始游戏 → 立刻停止"之后，那次启动仍会
	// 继续拉起客户端、并把阶段改回 running（审计里用 6 秒的假启动脚本复现过）。
	s.startEpoch++
	s.mu.Unlock()
	if busy {
		return fmt.Errorf("停止已在进行中")
	}
	go func() {
		s.set(PhaseStopping, "正在停止")
		if err := s.stopFlow(); err != nil {
			if s.Log != nil {
				s.Log.Error("停止未完全成功：%v", err)
			}
			s.set(PhaseError, firstLine(err.Error()))
			return
		}
		s.set(PhaseIdle, "未运行")
	}()
	return nil
}

// Refresh 依据端口实测修正阶段（供 UI 定期校准，例如手动杀进程后）。
func (s *Session) Refresh() {
	s.mu.Lock()
	phase := s.phase
	s.mu.Unlock()
	if phase == PhaseStarting || phase == PhaseStopping {
		return
	}
	running := svc.Listening(gameGatewayPort)
	switch {
	case running && phase != PhaseRunning:
		s.set(PhaseRunning, "运行中")
	case !running && phase == PhaseRunning:
		s.set(PhaseIdle, "未运行")
	}
	// 开了「退出后自动停服」时，状态描述要比"运行中"更具体一点：客户端已经不在，
	// 说明玩家把游戏关了、服务端只是还没走到停止那一步（或监控被关了）。
	// 只在运行中出现，不弹提示。
	if phase == PhaseRunning && running {
		if detail := s.clientGoneDetail(); detail != "" {
			s.set(PhaseRunning, detail)
		}
	}
}

// Active 报告会话是否处于非空闲状态（运行中/启动中/停止中）。
func (s *Session) Active() bool {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.phase != PhaseIdle
}

// StopBlocking 同步停止（供"关闭窗口时询问"流程使用，最长约 30 秒）。
func (s *Session) StopBlocking() {
	// 与 Stop 一样先作废在飞的启动流程（关闭窗口选"停止环境并退出"时最常见）
	s.mu.Lock()
	s.startEpoch++
	s.mu.Unlock()
	_ = s.stopFlow()
	s.set(PhaseIdle, "未运行")
}

// RunDir 返回本次会话的运行目录（编排程序打印的 Logs: 路径），未启动时为空。
func (s *Session) RunDir() string {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.runDir
}

func (s *Session) setRunDir(dir string) {
	s.mu.Lock()
	s.runDir = dir
	s.mu.Unlock()
}

// LatestRunDir 优先返回本次会话的运行目录；没有则回退到 runtime 下最近的 roles_* 目录。
// 供「导出诊断包」在"启动没成功、面板里没留下目录"时也能拿到现场。
func (s *Session) LatestRunDir() string {
	if dir := s.RunDir(); dir != "" && isDir(dir) {
		return dir
	}
	return newestRunDir(filepath.Join(s.Root, "server", "work", "dfo-lan", "runtime"))
}

// ---------- 内部流程 ----------

func (s *Session) startFlow(mode string, env []string) error {
	// 本次启动的代号：Stop/StopBlocking 会让它作废，下面每个"会留下副作用"的动作前都查一次。
	epoch := s.currentEpoch()

	// 存档配置：**先落盘再启动**。
	//
	// 为什么必须在最前面：活动档 local.json 是"服务端读哪个库"的唯一依据。全新整合包没有
	// 这份文件时，服务端会按它自己的默认档（PostgreSQL）去找数据库并以
	// `storage configuration incomplete` 失败 —— 失败点离原因很远。EnsureStorageRoute
	// 把 SQLite 档写实，两边就永远读同一份档。
	//
	// 失败（例如 local.json 不是合法 JSON、或写着别的引擎）一律挡住启动：带着读不懂的档
	// 去起服务端，只会得到一个更难诊断的报错。
	changed, err := config.EnsureStorageRoute(s.Root)
	if err != nil {
		if s.Log != nil {
			s.Log.Error("存档配置不可用：%v", err)
		}
		return err
	}
	if s.Log != nil {
		desc := config.DescribeStorageRoute(s.Root)
		if changed {
			s.Log.OK("存档：已落盘 SQLite 档 —— %s", desc)
		} else {
			s.Log.Info("存档：%s", desc)
		}
	}

	// 汉化 MOD 门禁：只挡住**调试档**。
	//
	// 历史原因：调试档走 probe 的完整链路（安装 WFP 回环隔离、按 breakpoints.txt 记录协议要点），
	// 叠加 MOD 的资源替换后行为不可预期。默认档（compat，「开始游戏」）现在走的是同一条编排链路，
	// 但它正是 MOD 被适配的那条路，门禁不能收紧；业主那边汉化未启用、这个组合本次无法实测，
	// 所以这里保持既有行为，不顺手放开也不收紧。
	//
	// 这里以前还兼作"服务端脚本是否支持 --server-only"的版本对齐判断；现在只有 Go 编排一条路，
	// 缺 CLI / 版本过旧由 runLauncher 直接报错并让玩家更新服务端程序（见 missingOrchestratorError），
	// 不需要在起库之前先猜一遍。
	if mode != ModeServerOnly && mode != ModeCompat && modtool.RuntimeEnabled(config.ClientDir(s.Root)) {
		return fmt.Errorf("汉化 MOD 尚未适配调试启动，请使用开始游戏；调试前可先关闭汉化")
	}
	// 汉化注入通道（2026-10-05「把汉化接回完整链路」，取代这里原先那行"不经过汉化启动宿主"的
	// 警告）：客户端由编排程序拉起，所以"要注入 localization.dll"必须经环境变量交给它
	// （见 clientWrapperEnvKey）—— 编排程序会改走汉化启动宿主，宿主自己起客户端、注入 dll，
	// 并把游戏客户端的 pid 报回来。
	//
	// 启用汉化但宿主/资源不可用时**直接报错**：绝不静默降级成一个"汉化看起来开着、文本却不
	// 生效"的客户端。位置刻意放在起存储之前 —— 缺资源是启动前就能判定的失败，不该先把数据库
	// 拉起来再报错。
	env, err = s.launchEnvWithLocalization(mode, env)
	if err != nil {
		return err
	}
	if svc.Listening(gameGatewayPort) {
		return fmt.Errorf("游戏网关端口 %d 已在监听：可能已有环境在运行，请先停止并检查残留进程", gameGatewayPort)
	}
	// 存档是内置 SQLite 的一个库文件：没有存储进程要起、没有端口要等，
	// 库与表结构由服务端首次连接时自己创建。
	s.set(PhaseStarting, "存档：SQLite（无需启动数据库进程）")

	// 记录客户端 trace 的基线时间：启动后若它没有更新，
	// 说明客户端本体根本没产生新日志（本次很可能没启动起来）。
	traceBefore := fileModTime(clientTracePath())

	// 记下"这次会话的客户端归谁管"：带客户端的档（默认档、调试档）由编排程序拉起，
	// 停止时启动器手里可能只有进程名可用（见 stopFlow 与 clientFromOrchestrator）。
	s.setClientFromOrchestrator(mode != ModeServerOnly)

	// 默认档与调试档走的是**同一条完整链路**：`dfolauncher launch --root <包根>`（不带
	// --server-only），与整合包里那两条路线入口脚本逐字相同 —— 服务端编排自己起网关、
	// 自己拉起客户端、自己安装 WFP 回环隔离。启动器**不再**自己 exec 一遍 DFO.exe：
	// 那样等于手里有第二份"拉客户端"的实现，业主真机上正是它把客户端拉起来又秒退。
	s.set(PhaseStarting, "启动游戏网关与客户端")
	if err := s.runLauncher(mode, env); err != nil {
		return err
	}
	if s.staleSince(epoch) {
		return fmt.Errorf("启动已被「停止游戏」取消")
	}
	// 编排程序只保证"已把客户端交出去"（run.json / client.log 出现），不代表游戏界面真的出现；
	// 这里在后台兜底核实，避免把"没起来"显示成"运行中"。
	if mode != ModeServerOnly {
		go s.verifyClient(mode, traceBefore)
	}
	return nil
}

// ---------- 汉化 dll 的注入通道 ----------

// ensureLocalizationWrapper 是"补齐汉化启动宿主"的注入点（生产实现即 modtool.EnsureWrapper）。
//
// 抽成包级变量是为了让两条边界能被单测证明**且不碰网络**：启用汉化而宿主不可用时必须明确报错、
// 宿主就位时必须把包装变量交给编排程序；真实实现在资源缺失时会去下载约 66 MB
// （与 orchestratorCommand / sessionReadyProbe / probeOrchestratorHelp 同一手法）。
//
// 只有一个源：业主 2026-10-07 已移除"取不到就改用备用源重下整份"那条路
// （modtool.EnsureWrapperWithFallback 已删除），取不到就如实报错。
var ensureLocalizationWrapper = func(ctx context.Context, client, endpoint, branch string,
	progress func(done, total int64)) (modtool.Wrapper, error) {
	return modtool.EnsureWrapper(ctx, client, endpoint, branch, progress)
}

// launchEnvWithLocalization 按档位把"汉化 dll 的注入通道"并进本次启动的环境。
//
//   - 仅启动服务端（ModeServerOnly）：客户端由玩家自己开，与汉化宿主无关 —— 不查资源、不报错，
//     环境原样返回（汉化开着也照样能只起服务端）；
//   - 带客户端的档：启用汉化时并入 DFO_CLIENT_WRAPPER / DFO_CLIENT_WRAPPER_DLL 两个变量；
//     未启用汉化时环境原样返回（默认档行为一个字不变）。
func (s *Session) launchEnvWithLocalization(mode string, env []string) ([]string, error) {
	if mode == ModeServerOnly {
		return env, nil
	}
	wrapperEnv, err := s.localizationWrapperEnv()
	if err != nil {
		return env, err
	}
	return withEnv(env, wrapperEnv), nil
}

// localizationWrapperEnv 按"汉化是否启用"给出要注入给会话编排的包装变量（见 clientWrapperEnvKey）。
//
//   - 未启用汉化 → 返回 nil：默认档行为一个字不变（这是本函数的第一约束）；
//   - 已启用汉化 → 返回宿主与 dll 两个绝对路径，编排程序据此把客户端交给汉化宿主拉起；
//   - 启用汉化但宿主/dll 不在盘上 → 先补齐（有界，见 localizationEnsureTimeout），补不齐就
//     报出可执行的错：去哪儿重新启用一次汉化、或者怎么先把汉化关掉。
//
// 这里产出的是**环境变量**，不是 argv：编排程序的参数、client.log 行、退出码与
// run.json / probe.json 字段都是两个仓库之间钉住的契约，一律不动。
func (s *Session) localizationWrapperEnv() ([]string, error) {
	clientDir := config.ClientDir(s.Root)
	if !modtool.RuntimeEnabled(clientDir) {
		return nil, nil
	}
	// 资源包不在本机时才提示（正常路径上这里只做几次 stat + 哈希，不打日志也不改状态）。
	if !modtool.BundleReady(clientDir) {
		if s.Log != nil {
			s.Log.Info("汉化资源包不在本机，正在补齐（约 %.0f MB，仅此一次）…",
				float64(modtool.BundleSize())/(1024*1024))
		}
		s.set(PhaseStarting, "正在补齐汉化资源")
	}
	endpoint, branch := config.SelfUpdateSource(s.Root)
	ctx, cancel := context.WithTimeout(context.Background(), localizationEnsureTimeout)
	defer cancel()
	wrapper, err := ensureLocalizationWrapper(ctx, clientDir, endpoint, branch, nil)
	if err != nil {
		return nil, fmt.Errorf("已启用汉化，但汉化启动宿主不可用：%w；"+
			"请在「MOD 工具」页重新启用一次汉化（会重新下载并补齐资源），或先关闭汉化再启动", err)
	}
	if wrapper.Host == "" || wrapper.DLL == "" {
		// RuntimeEnabled 为真时 EnsureWrapper 不该给出空路径。真出现了也不能放行：空路径到了
		// 编排程序那边就是"没有启用包装"，汉化会静默失效 —— 那正是这次要消灭的现象。
		return nil, fmt.Errorf("已启用汉化，但没能确定汉化启动宿主的位置；" +
			"请在「MOD 工具」页重新启用一次汉化，或先关闭汉化再启动")
	}
	if s.Log != nil {
		s.Log.OK("已启用汉化：客户端将由汉化启动宿主拉起（注入 %s）", filepath.Base(wrapper.DLL))
		s.Log.Info("汉化启动宿主：%s", wrapper.Host)
	}
	return []string{
		clientWrapperEnvKey + "=" + wrapper.Host,
		clientWrapperDLLEnvKey + "=" + wrapper.DLL,
	}, nil
}

// ---------- 会话编排 CLI 的定位与能力校验 ----------

// goOrchestratorExe 是服务端自带的 Go 编排 CLI 文件名（不含扩展名）。
// 编译产物约定在 <包根>/server/work/dfo-lan/bin/ 下（见服务端 cmd/dfolauncher）。
const goOrchestratorExe = "dfolauncher"

// 日志里用来说明"这次走的是哪条编排路径"的文案（可观测性要求：玩家与我们都要一眼看出）。
const (
	launchEngineGo = "Go（dfolauncher launch）"
	// launchEngineGoWithClient 是"完整链路（含客户端）"那一档的引擎行。
	//
	// 为什么要跟上面那条分开："只起服务端"与"连客户端一起拉起来"在排查时是完全不同的两件事
	// （前者本来就不该有客户端）。默认档（compat）与调试档走的都是完整链路。
	launchEngineGoWithClient = "Go（dfolauncher launch，含客户端）"
	stopEngineGo             = "Go（dfolauncher stop）"
)

// launchEngineLabel 按档位给出引擎行：只有「仅启动服务端」那一档不带客户端。
func launchEngineLabel(mode string) string {
	if mode == ModeServerOnly {
		return launchEngineGo
	}
	return launchEngineGoWithClient
}

// orchestratorHelpTimeout 是 `<exe> --help` 能力探测的上限。
//
// 探测只是"盘上这份程序到底能不能用"的判断，绝不能变成新的挂死点：盘上那份文件被杀软判为
// 可疑时是被挂起而不是报错，CombinedOutput 会一直等下去，把整个启动流程堵在"准备启动"。
const orchestratorHelpTimeout = 10 * time.Second

// logsLinePrefix 是编排程序宣告"本次会话目录"的那一行前缀（"Logs: <目录>"）。
//
// 这是启动器与编排程序之间的既有输出契约（adoptRunDirIfMissing 是它缺失时的兜底）：
// 前缀在这里只定义一次，免得解析处与组装处日后走样。
const logsLinePrefix = "Logs:"

// missingOrchestratorError 造出"没有可用的会话编排 CLI"这条可执行报错。
//
// 这是启动/停止链路上唯一一种"程序不在/太旧"的失败形态，所以文案必须给出去哪儿拿：
// CLI 由服务端程序（发布仓库的 server-bin 预编译包）提供，整合包本身可能只是没带上它。
// sub 用调用方的子命令名（launch / stop），玩家据此能看懂是哪一步缺能力。
func missingOrchestratorError(root, sub string) error {
	return fmt.Errorf("缺少服务端 Go 编排 CLI：%s 不存在、或该版本不支持 %s 子命令；"+
		"请更新服务端程序（启动器「更新」页 / 发布仓库的 server-bin 预编译包）",
		OrchestratorCandidates(root)[0], sub)
}

// OrchestratorCandidates 返回会话编排 CLI 的候选路径（按优先级）：
// 先 Windows 的 .exe，再跨平台的无扩展名同名文件（后者在非 Windows 上是唯一可能存在的那个）。
// 导出给体检（internal/check）复用：路径约定只在这一处定义，免得两处日后走样。
func OrchestratorCandidates(root string) []string {
	base := filepath.Join(root, "server", "work", "dfo-lan", "bin", goOrchestratorExe)
	return []string{base + ".exe", base}
}

// probeOrchestratorHelp 取回某个候选可执行文件的 `--help` 输出，用于判断它支持哪些子命令。
// 抽成包级变量是为了让"探测 + 选择"能被单测覆盖：测试里不必造一份真的 PE 文件。
var probeOrchestratorHelp = runOrchestratorHelp

// runOrchestratorHelp 执行 `<exe> --help`，返回 stdout+stderr 的**合并**输出。
//
// 实现已收敛到 internal/proc/subcommand.go（会话编排、内层 PVF、存储初始化三处同口径）；
// 这里只保留包级变量 probeOrchestratorHelp 作为单测注入点（测试里造不出真的 PE）。
func runOrchestratorHelp(exe string) (string, bool) {
	return proc.HelpOutput(exe)
}

// helpSupportsSubcommand 报告 usage 文本里是否真的出现了子命令 sub（实现见 internal/proc）。
func helpSupportsSubcommand(help, sub string) bool {
	return proc.HelpNamesSubcommand(help, sub)
}

// OrchestratorProbe 报告会话编排 CLI 在盘上的落地情况与能力，供体检（internal/check）复用。
//
// 与启动流程用的是同一套判定（存在性 + `--help` 整词匹配），因此不会出现"体检说能启动、
// 启动却说不能用"这种自相矛盾。导出它的理由：这两处对"什么算可用的编排程序"必须只有一个答案。
//
//   - exe      ：命中的候选路径；一个都不存在时给最优先的那个候选（仅用于提示文案）
//   - exists   ：至少有一个候选文件存在
//   - supports ：其中一份自述支持 sub 子命令
func OrchestratorProbe(root, sub string) (exe string, exists, supports bool) {
	candidates := OrchestratorCandidates(root)
	found := ""
	for _, candidate := range candidates {
		if !fileExists(candidate) {
			continue
		}
		if found == "" {
			found = candidate
		}
		if help, ok := probeOrchestratorHelp(candidate); ok && helpSupportsSubcommand(help, sub) {
			return candidate, true, true
		}
	}
	if found != "" {
		return found, true, false
	}
	if len(candidates) == 0 {
		return "", false, false
	}
	return candidates[0], false, false
}

// resolveOrchestrator 找出一份**确实支持 sub 子命令**的 dfolauncher CLI；没有就返回 false。
//
// 为什么要探能力、而不是"文件在不在"：整合包里那份可能是旧构建（只认 stop / check /
// start-storage），直接调 launch 会以 "unknown subcommand" 退出，玩家只看到一句
// "会话编排异常退出"。启动器会自我更新、服务端文件却不会跟着更新，所以版本对齐不能假设
// —— 唯一可靠的办法是直接问程序本人（`--help`）。
func resolveOrchestrator(root, sub string) (string, bool) {
	exe, _, supports := OrchestratorProbe(root, sub)
	if !supports {
		return "", false
	}
	return exe, true
}

// orchestratorLaunchArgs 组装 `dfolauncher launch` 的完整参数（纯函数，便于单测）。
//
// 只用启动器真正需要的开关：--root 指整合包根；--server-only 表示"只起服务端"
// （**只有** ModeServerOnly 才加它 —— 带上它就等于"客户端没人拉"，而那正是业主真机上
// 客户端消失的原因）；--source-build 让编排程序改用源码候选程序。
// 其余开关（--json-mode / --repair-profile / --tag）各有默认值，启动器不介入。
func orchestratorLaunchArgs(root, mode string, sourceBuild bool) []string {
	args := []string{"launch", "--root", root}
	if mode == ModeServerOnly {
		args = append(args, "--server-only")
	}
	if sourceBuild {
		args = append(args, "--source-build")
	}
	return args
}

// orchestratorStopArgs 组装 `dfolauncher stop` 的完整参数（纯函数，便于单测）。
func orchestratorStopArgs(root string) []string {
	return []string{"stop", "--root", root}
}

// logLaunchEngine 记下"这次会话编排走的是哪条路"。
//
// 这是排查的第一性问题：玩家报"启动失败"时，日志里没有这一行就无从判断编排程序到底有没有
// 被调用、用的是盘上哪一份程序。
func (s *Session) logLaunchEngine(label string) {
	if s.Log != nil {
		s.Log.Info("[启动] 会话编排：%s", label)
	}
}

// runLauncher 编排一次游戏会话：只用服务端自带的 Go 编排 CLI（dfolauncher launch）。
//
// 为什么不再留第二条路（2026-10-05 业主决策）：Python 回退会让"这台机器到底需不需要 Python"
// 变得不可知 —— 一台只是没装 Python 的机器会静默地走另一条差异很大的链路，排查与验收都失去
// 基准。所以这里改为**能力判定失败即报错**：CLI 不在、或它自述不支持 launch（旧构建），
// 都返回 missingOrchestratorError，让玩家去更新服务端程序（那是唯一正确的修法）。
//
// env 是额外注入的环境变量（见 Session.Env）：按 os.Environ() 的继承语义给子进程，
// 一路传到网关与游戏服务端。
func (s *Session) runLauncher(mode string, env []string) error {
	exe, ok := resolveOrchestrator(s.Root, "launch")
	if !ok {
		return missingOrchestratorError(s.Root, "launch")
	}
	s.logLaunchEngine(launchEngineLabel(mode))
	return s.runGoLauncher(exe, mode, env)
}

// runGoLauncher 用服务端自带的 Go 编排 CLI 完成会话编排。
//
// 工作目录、注入的环境变量、逐行日志转发（含 `Logs:` 解析）、网关就绪提示、超时预算、
// 失败时附带日志尾部 —— 这些都是既有可观测契约，从 Python 脚本换成 Go 编排时刻意保持不变，
// 免得玩家侧"升级后诊断反而变弱"。
//
// 两种等待语义，按"这次编排带不带客户端"分：
//   - 带客户端（默认档 / 调试档）：编排程序是**会话宿主** —— 它自己起网关、拉起客户端、
//     看护到客户端退出，然后拆隔离、停网关。所以这里只等"会话真的起来了"就把进程交给后台
//     （见 handOverSessionHost），绝不等整局退出；
//   - 只起服务端（ModeServerOnly）：没有客户端要等，语义与以前一致（编排返回才算这次调用结束）。
func (s *Session) runGoLauncher(exe, mode string, env []string) error {
	// launchedAt 是"这一次拉起编排程序"的时刻，失败时用它挑出**本次**新建的会话目录
	// （见 sessionLogDetailSince）：上一次会话留下的 gateway.err 绝不能被挂到这次失败上。
	// 取在构造命令之前 —— 从这一刻起出现的会话目录都属于本次启动。
	launchedAt := time.Now()
	cmd := orchestratorCommand(exe, orchestratorLaunchArgs(s.Root, mode, s.SourceBuild)...)
	cmd.Dir = s.Root
	// 继承 Session.Env（游戏模式开关、DFO_ENABLE_OBSERVER=0、Lua 规则脚本目录等）：
	// 编排程序同样按继承语义把环境交给网关与客户端。
	cmd.Env = withEnv(os.Environ(), env)
	// entered 记录**本次**编排有没有自己宣告会话目录（`Logs:` 行）：失败时用它区分"还没进入
	// 会话"（预检就挂了，日志尾部没有价值）与"进去之后失败"（后者值得把 gateway.err 尾部带出来）。
	//
	// 不能用"s.RunDir() 是否为空"来判断：上一次会话的目录会一直留在 Session 里，
	// 拿它当判据会把"这次刚起步就失败了"误判成"已经进入会话"。
	entered := false
	// tail 保留编排程序输出的**最后若干行**（见 proc.LineTail）：它退出码非 0 时，
	// 那几行就是"到底哪儿失败了"的唯一线索 —— 2026-10-05 玩家真机上正是这一段被丢掉了。
	tail := proc.NewLineTail(orchestratorTailLines)
	sink := proc.NewLineWriter(func(line string) {
		if strings.HasPrefix(strings.TrimSpace(line), logsLinePrefix) {
			entered = true
		}
		tail.Add(line)
		s.logLaunchLine(line)
	})
	cmd.Stdout = sink
	cmd.Stderr = sink

	if err := cmd.Start(); err != nil {
		// 起不来：架构不符、被杀软拦下、文件损坏，或盘上那份根本不是可执行文件。
		// 没有第二条路可退，所以错误里必须带上程序路径与底层原因。
		return fmt.Errorf("无法启动会话编排 CLI（%s）：%w", exe, err)
	}

	// hostMode：这次编排带着客户端一起跑到底（见上面的两种等待语义）。
	hostMode := mode != ModeServerOnly

	done := make(chan error, 1)
	go func() {
		err := cmd.Wait()
		sink.Flush()
		done <- err
	}()

	timeout := time.After(sessionLaunchTimeout)
	tick := time.NewTicker(500 * time.Millisecond)
	defer tick.Stop()
	gatewayReady := false

	for {
		select {
		case err := <-done:
			if err != nil {
				if !entered {
					// "还没进入会话"= 预检阶段就挂了：真正的原因就在它自己的输出里，
					// 所以这里必须把末尾原文带出来（见 orchestratorTailDetail）。
					//
					// 但**只靠编排程序的输出不够**：网关（wireprobe）是它的子进程，网关失败的
					// 原因只落在本次会话目录的 gateway.err 里，编排程序自己只会说一句
					// "网关进程在写出 ready.json 之前就退出了（退出即失败，请查 gateway.err）"。
					// 2026-10-05 业主真机的现场就是这样：点「开始游戏」报
					//   "启动失败：会话编排异常退出（尚未进入会话…）：exit status 1"
					// 加一条两屏长的命令行，而真正的原因
					//   "listen tcp4 127.0.0.2:61857: bind: An attempt was made to access a socket
					//    in a way forbidden by its access permissions."
					// 从头到尾没有出现在任何一句玩家看得见的报错里 —— 一句"请查 gateway.err"
					// 不足以让玩家（或我们）知道去哪儿看、看什么。所以这里把**本次**会话目录的
					// gateway.err / helper.err 末尾一并带出来（旧会话目录不会被误取，见
					// sessionLogDetailSince）。
					return fmt.Errorf("会话编排异常退出（尚未进入会话，CLI：%s）：%v%s%s%s",
						exe, err, orchestratorTailDetail(tail), missingPrebuiltHint(s.Root),
						sessionLogDetailSince(s.Root, launchedAt))
				}
				return fmt.Errorf("会话编排异常退出：%v%s%s", err, s.startupErrorDetail(), orchestratorTailDetail(tail))
			}
			if s.Log != nil {
				s.Log.OK("会话编排执行完成")
			}
			s.adoptRunDirIfMissing()
			return nil
		case <-tick.C:
			if !gatewayReady && svc.Listening(gameGatewayPort) {
				gatewayReady = true
				s.set(PhaseStarting, "网关已就绪，正在拉起客户端")
			}
			// 会话宿主：网关在监听 + 客户端进程已经出现 = 这次启动真的成了。立刻交棒，
			// 不等它整局跑完（那会把 180 秒预算花在一次**正常**启动上并报成"启动超时"）。
			if hostMode && sessionReadyProbe() {
				return s.handOverSessionHost(done)
			}
		case <-timeout:
			// 已经等满整个预算说明环境本身卡住了（端口占用、磁盘、依赖缺失）：这里没有第二条
			// 编排路径可退，重跑一遍只会把玩家的等待时间翻倍而不带来新信息。
			return fmt.Errorf("启动超时（180 秒未完成），请检查运行日志")
		}
	}
}

// orchestratorCommand 创建会话编排 CLI 的进程（生产实现即 proc.Command）。
//
// 抽成包级变量是为了让"完整链路只等会话就绪、绝不整局等待"这条核心语义能被单测证明：
// 真起一份 dfolauncher 需要网关、客户端与管理员权限，测试机上既没有也不该有
// （与 probeOrchestratorHelp / resolveOrchestrator 同一手法）。
var orchestratorCommand = proc.Command

// sessionReadyProbe 报告"这次完整链路的会话是不是真的起来了"。
//
// 判据只有两条，都是既有事实：
//   - 网关（7001）在监听：编排程序拿到 ready.json 之后才会去拉客户端，所以它必定先成立；
//   - 客户端进程（DFO.exe）已经出现：这才是"编排程序真的把客户端拉起来了"的证据。
//     只有网关就绪时可能是客户端还在慢慢启动（客户端冷启动实测 10~30 秒），也可能是它
//     起来了又秒退 —— 两种都不该当成启动成功。
//
// 抽成包级变量同 orchestratorCommand：测试机上没有真的客户端可等。
var sessionReadyProbe = func() bool {
	return svc.Listening(gameGatewayPort) && len(proc.FindByName(clientExeName)) > 0
}

// handOverSessionHost 把"已经起来的会话"交给后台：编排程序继续守着客户端，启动器不再等它。
//
// 为什么必须这样（而不是等 cmd.Wait 返回）：完整链路的 dfolauncher 会一直运行到客户端退出
// —— 它负责看护客户端、结束时拆掉 WFP 隔离、停网关。等它返回就等于"启动流程要等到玩家关掉
// 游戏才结束"，而 sessionLaunchTimeout 会在 180 秒到点，把一次**正常**启动报成"启动超时"，
// 界面也一直停在"启动中"（业主真机上"界面卡住"的一半原因）。
//
// 交出去的只是"等待"：输出仍由 LineWriter 实时转进日志，进程退出时补一行结论。
// 进程是启动器的子进程、没有共享控制台，启动器退出不会带走它 —— 这与两条路线入口脚本在
// 控制台里一直跑着是同一个事实。
func (s *Session) handOverSessionHost(done <-chan error) error {
	s.adoptRunDirIfMissing()
	if s.Log != nil {
		s.Log.OK("会话编排：完整链路已在后台运行（网关 %d 已监听，%s 已拉起）", gameGatewayPort, clientExeName)
		s.Log.Info("客户端关闭后由编排程序自己拆除网络隔离并停止网关（也可点「停止游戏」立即收尾）")
	}
	go func() {
		err := <-done
		if s.Log == nil {
			return
		}
		if err != nil {
			s.Log.Warn("会话编排已退出：%v（客户端已关闭；若还有残留可点「停止游戏」收尾）", err)
			return
		}
		s.Log.Info("会话编排已退出（客户端已关闭，网关与回环隔离由它自己收尾）")
	}()
	return nil
}

// adoptRunDirIfMissing 在编排程序**没有**打印 `Logs:` 时，用 runtime 下最新的 roles_* 目录
// 补上"本次会话目录"。
//
// 为什么需要：完整链路的 `Logs: <目录>` 是编排程序在**会话收尾时**才打印的（见服务端
// clientrun.go），而启动器在"会话刚起来"时就要交棒（handOverSessionHost），那一刻日志里
// 根本还没有这一行。缺了它，本次会话目录就会从日志里消失、verifyClient 的 client.log 检查
// 被跳过、诊断包也少一份现场 —— 对玩家来说这就是"升级后诊断反而变弱"。
//
// 只在**编排已经进入会话**时补一次，不参与失败路径的任何判定；
// 目录确实不存在（例如编排只做了预检）时保持为空，不编造。
func (s *Session) adoptRunDirIfMissing() {
	if s.RunDir() != "" {
		return
	}
	dir := newestRunDir(filepath.Join(s.Root, "server", "work", "dfo-lan", "runtime"))
	if dir == "" {
		return
	}
	s.setRunDir(dir)
	if s.Log != nil {
		s.Log.Info("[启动] 本次运行日志目录：%s（编排程序未打印 Logs:，按最新会话目录推定）", dir)
	}
}

// takeClientPID 取出并清空监控线程记下的客户端 PID（停服时按 PID 结束客户端要用它）。
func (s *Session) takeClientPID() int {
	s.mu.Lock()
	defer s.mu.Unlock()
	pid := s.clientPID
	s.clientPID = 0
	return pid
}

// clientAliveInjected 报告"客户端存活判断是否被测试注入"。加锁读取，避免数据竞争。
func (s *Session) clientAliveInjected() bool {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.clientAlive != nil
}

// clientRunning 报告游戏客户端进程是否还在（默认走进程快照；测试可替换）。
func (s *Session) clientRunning() bool {
	s.mu.Lock()
	fn := s.clientAlive
	s.mu.Unlock()
	if fn != nil {
		return fn()
	}
	return len(proc.FindByName(clientExeName)) > 0
}

// stopEnvironment 执行一次停服（默认 stopFlow；测试可替换）。
func (s *Session) stopEnvironment() error {
	s.mu.Lock()
	fn := s.stopEnv
	s.mu.Unlock()
	if fn != nil {
		return fn()
	}
	return s.stopFlow()
}

// clientGoneDetail 在"开了自动停服、服务端仍在运行、客户端却已不在"时返回一句
// 更具体的描述；其余情况返回空串（调用方保持原描述）。
func (s *Session) clientGoneDetail() string {
	s.mu.Lock()
	on := s.AutoStopOnClientExit
	s.mu.Unlock()
	if !on || s.clientRunning() {
		return ""
	}
	return "运行中（已锁定客户端退出检测）"
}

// cancelClientMonitor 叫停客户端监控并复位标记（幂等；从未启动时什么也不做）。
//
// 复位 monitorStarted 是必要的：玩家可以在同一次启动器会话里反复「开始游戏 / 停止游戏」，
// 不复位的话第二次启动就不会再有监控了。
func (s *Session) cancelClientMonitor() {
	s.mu.Lock()
	cancel := s.watchCancel
	s.watchCancel = nil
	s.monitorStarted = false
	s.mu.Unlock()
	if cancel != nil {
		close(cancel)
	}
	s.cancelPIDProbe()
}

// logLaunchLine 转发会话编排的一行输出，并修正其中会误导玩家的说法：
//   - "Logs: <目录>" 记下本次运行目录（核实客户端、导出诊断包都要用它）；
//   - "Client launch requested. UI/gameplay acceptance remains separate." 是编排程序在声明
//     "只确认已发出启动请求、不校验画面"，不能让它读起来像"启动成功"。
func (s *Session) logLaunchLine(line string) {
	if s.Log == nil {
		return
	}
	trimmed := strings.TrimSpace(line)
	switch {
	case strings.HasPrefix(trimmed, logsLinePrefix):
		dir := strings.TrimSpace(strings.TrimPrefix(trimmed, logsLinePrefix))
		s.setRunDir(dir)
		s.Log.Info("[启动] 本次运行日志目录：%s", dir)
	case strings.Contains(trimmed, "Client launch requested"):
		s.Log.Warn("[启动] 已请求启动游戏客户端（脚本不校验画面是否出现，稍后自动核实）")
	default:
		s.Log.Info("[启动] %s", line)
	}
}

// verifyClient 在会话编排交棒之后核实客户端到底有没有起来。
//
// 编排程序的"成功"只意味着它已经把客户端交了出去（run.json / client.log 出现）：实测存在
// 编排报成功、客户端却完全没启动的现场（没有 client.log、客户端也没有新 trace）。
// 因此这里以"进程存在 / client.log 出现 / DFO.trc 有新内容"三者之一为准，
// 都不满足就明确报出来，避免把"没起来"显示成"运行中"。
func (s *Session) verifyClient(mode string, traceBefore time.Time) {
	if s.Log == nil {
		return
	}
	const (
		deadline = 30 * time.Second
		step     = time.Second
	)
	runDir := s.RunDir()
	clientLog := ""
	if runDir != "" {
		clientLog = filepath.Join(runDir, "client.log")
	}

	for waited := time.Duration(0); waited < deadline; waited += step {
		time.Sleep(step)
		if pids := proc.FindByName("DFO.exe"); len(pids) > 0 {
			s.Log.OK("已确认游戏客户端正在运行（DFO.exe · PID %d）", pids[0])
			return
		}
		if clientLog != "" && fileExists(clientLog) {
			s.Log.OK("已确认客户端启动记录：%s", clientLog)
			return
		}
		if now := fileModTime(clientTracePath()); !now.IsZero() && now.After(traceBefore) {
			s.Log.OK("客户端本体已产生新日志（DFO.trc 已更新），本次启动有效")
			return
		}
	}

	// 用户已停止、或启动已经失败：不必再补一条"未启动"
	if phase, _ := s.Status(); phase != PhaseRunning {
		return
	}
	trace := filepath.Base(clientTracePath())
	if mode == ModeInteractive {
		// 调试档（probe）：失败几乎总是 probe 自身的问题
		s.Log.Warn("调试模式（probe）未能拉起客户端：没有 client.log，客户端本体也没有新日志（%s 未更新）", trace)
		if runDir != "" {
			s.Log.Warn("本次运行日志目录：%s", runDir)
		}
		s.Log.Warn("请改用底部的「开始游戏」（原生启动，不依赖 probe）；probe 的失败细节可用「导出诊断包」交开发者")
	} else {
		// 默认档（原生启动）：没起来就是客户端本身/环境的问题
		s.Log.Warn("未能确认游戏客户端已启动：没有 DFO.exe 进程，也没有新的客户端日志（%s 未更新）", trace)
		if runDir != "" {
			s.Log.Warn("本次运行日志目录：%s", runDir)
		}
		s.Log.Warn("可在任务管理器确认 DFO.exe 是否出现；仍异常请点「快捷」页的「导出诊断包」把 zip 发给提供者")
	}

	// 状态栏同步降级，避免首页仍显示成一切正常的"运行中"
	s.set(PhaseRunning, "未见客户端，详见运行日志")
	if s.Alert != nil {
		if mode == ModeInteractive {
			s.Alert("调试模式（probe）没有拉起客户端——请改用「开始游戏」")
		} else {
			s.Alert("游戏客户端没有启动起来（未见 DFO.exe）——请查看运行日志或导出诊断包")
		}
	}
}

// clientTracePath 返回 DFO 客户端自带的 trace 文件路径。
// 客户端每次启动都会改写它，所以它的修改时间是"客户端到底有没有跑起来"的可靠证据。
func clientTracePath() string {
	home, err := os.UserHomeDir()
	if err != nil || home == "" {
		return ""
	}
	return filepath.Join(home, "AppData", "LocalLow", "DNF", "DFO.trc")
}

// fileModTime 返回文件修改时间；文件不存在或不可读时返回零值。
func fileModTime(path string) time.Time {
	if path == "" {
		return time.Time{}
	}
	st, err := os.Stat(path)
	if err != nil {
		return time.Time{}
	}
	return st.ModTime()
}

func isDir(path string) bool {
	st, err := os.Stat(path)
	return err == nil && st.IsDir()
}

// busyPorts 把「端口 → 是否在监听」收敛成"还在监听的端口号"（保持传入顺序，便于文案稳定）。
func busyPorts(states map[int]bool, ports []int) []string {
	still := make([]string, 0, len(ports))
	for _, p := range ports {
		if states[p] {
			still = append(still, fmt.Sprint(p))
		}
	}
	return still
}

// waitGatewayPortsFree 有界等待端口真正释放，返回预算内**仍未**释放的端口号（已格式化成文案用的
// 字符串；空切片 = 全部释放）。
//
// 首次探测放在睡眠之前：端口本来就空闲（正常停止路径）时零等待，停服不会被这层等待拖慢。
// 释放判定的那一次探测同时就是"复测"（旧实现里的那次 retry 被它覆盖；拿它作准是因为它看到的是
// 释放发生之后的事实，比"等 300ms 再探一次"更强）。
func (s *Session) waitGatewayPortsFree(ports []int) []string {
	deadline := time.Now().Add(stopPortWaitBudget)
	// 等待只记一次日志：预算是 10 秒 / 250ms 一轮，逐轮打印会把日志面板刷爆。
	loggedWait := false
	for {
		still := busyPorts(stopPortsListeningHook(ports...), ports)
		if len(still) == 0 {
			return nil
		}
		if !time.Now().Before(deadline) {
			return still
		}
		if !loggedWait {
			loggedWait = true
			if s.Log != nil {
				s.Log.Info("停止收尾：端口 %s 仍在监听，最多等 %s 让它退出…",
					strings.Join(still, "、"), stopPortWaitBudget)
			}
		}
		time.Sleep(stopPortPollInterval)
	}
}

func (s *Session) stopFlow() error {
	// 先叫停客户端监控：本次停止可能是玩家手动点的、也可能是监控自己触发的，无论哪种
	// 都不该再让监控并发地走一遍停服流程。下一次 Start 会重新起一个。
	s.cancelClientMonitor()

	// 先结束游戏客户端（与"玩家先退游戏再关服务端"的顺序一致）。两条来源：
	//
	//  1. 监控线程锁定到的 PID（客户端现在一律由会话编排程序拉起，PID 只能探测得到）；
	//     用 KillTree 而非单进程结束：客户端会派生 CEF.exe / BlackCipher 等子进程。
	//     先"看一眼"PID，成功结束之后再清空：以前是先 take（清空）再杀，杀失败（提权/反作弊保护的
	//     客户端）时 PID 就永久丢了 —— 之后任何一次停止都不再重试，界面却报"环境已完全停止"。
	//  2. 探测还没锁定（或本来锁不到）时按进程名兜底 —— 只对"客户端归编排程序管"的会话生效：
	//     那种客户端是 dfolauncher 那个 Job 里的子进程，启动器手里没有它的 PID。
	//     客户端一退出，编排程序就会自己拆 WFP 隔离、收掉 Job 里的子进程并停网关，
	//     所以这里结束 DFO.exe 就够了，不需要去动编排程序本体。
	//     「仅启动服务端」档的客户端是玩家自己开的，绝不能被我们结束掉。
	if pid := s.clientPIDForWatch(); pid > 0 {
		if err := proc.KillTree(pid); err != nil {
			if s.Log != nil {
				s.Log.Warn("结束客户端进程树失败（PID %d）：%v（保留该 PID，下次停止会重试）", pid, err)
			}
		} else {
			s.takeClientPID()
			if s.Log != nil {
				s.Log.Info("已结束游戏客户端（PID %d，含子进程）", pid)
			}
		}
	}
	s.mu.Lock()
	clientOwned := s.clientFromOrchestrator
	s.mu.Unlock()
	if clientOwned {
		if hit := proc.KillByNames(clientExeName); len(hit) > 0 && s.Log != nil {
			s.Log.Info("已结束由会话编排拉起的客户端：%s（关闭后编排程序会自己收尾）", strings.Join(hit, "、"))
		}
	}

	// 先并发结束服务端/probe 系列进程（不依赖停止编排的后置步骤）。
	//
	// 为什么要在编排之前做：停止编排会对这些镜像名**逐个**调 taskkill，而 taskkill 即使找不到
	// 进程也要花约 240ms 启动+返回，串行就是约 1.4 秒 —— 这是整个停止流程里最大的一块纯等待，
	// 且它做的事（强杀同名进程）与下面这次并发调用等价。这里先并发做掉，编排程序里那些调用
	// 就会全部快速落空（进程已不存在），耗时随之归零。
	//
	// 语义不变：同样是 /F 强杀同名全部进程；编排程序仍是**首选路径**，这里只是替它清掉前置工作。
	if hit := stopKillImagesHook(serverImageNames...); len(hit) > 0 && s.Log != nil {
		s.Log.Info("已结束服务端相关进程：%s", strings.Join(hit, "、"))
	}

	// 停止编排：服务端自带的 Go CLI（dfolauncher stop）。清理顺序是 服务端/probe → 收尾；
	// 没有存储服务要停（存档是内置 SQLite 的一个库文件）。
	//
	// 兜底顺序（自上而下，任何一步失败都继续往下走）：
	//   1. Go 编排（仅当它自述支持 stop）→ 2. 端口复核 → 还有占用才报错。
	s.runStopOrchestration()

	// 端口复核：停止脚本成功时端口已经释放，这一步能直接命中。
	//
	// 2026-10-05 现场（Fix 2）：编排 stop 返回 1 的同一秒进程还在退出、端口仍被监听，
	// 旧代码只复测一次就报"停止后仍有端口被占用"，几秒后玩家点「开始游戏」又被它挡住。
	// 改成**有界等待**：端口一释放立刻继续，最多等 stopPortWaitBudget（每 stopPortPollInterval
	// 探一次）。这样"正在关闭中"不再被误报成一次故障，而真正没停下来时照样如实报"仍被占用"
	// —— 绝不为了让玩家安心就改成乐观结论。
	//
	// "没有自己人占着"与"端口空闲"在判定上是同一件事：portguard 的 BlockedNow 就是
	// "网关端口仍在监听"（见 internal/portguard 的 checkWith）。所以这里的每一次探测同时覆盖
	// 两者；真的还占着时，下面仍会经 Session.PortBlocked 去问 portguard"是谁占着"。
	ports := []int{gameGatewayPort}
	still := s.waitGatewayPortsFree(ports)

	if len(still) > 0 {
		// 端口被占 = 收尾没做完。默认文案只报"哪个端口"，这里补上"谁占着、能不能清"：
		// 现场反馈（2026-10-05）就是这句话之后玩家不知道下一步该点哪里。
		summary := fmt.Sprintf("以下端口仍被占用：%s（可能有残留进程）", strings.Join(still, "、"))
		hint := "可在任务管理器结束对应进程，或点「停止游戏」重试。"
		var report any
		if s.PortBlocked != nil {
			if rep, sum, h := s.PortBlocked(); sum != "" {
				report, summary, hint = rep, sum, h
			}
		}
		if s.Log != nil {
			s.Log.Warn("停止后仍有端口被占用：%s", summary)
			if hint != "" {
				s.Log.Warn("%s", hint)
			}
		}
		return &PortBlockedError{Summary: summary, Hint: hint, Report: report}
	}
	if s.Log != nil {
		s.Log.OK("环境已完全停止")
	}
	return nil
}

// PortBlockedError 是"停止之后端口仍被占用"的结论。
//
// 为什么单独一个类型而不是 fmt.Errorf：界面要拿**结构化**的占用者清单（PID / 进程名 /
// 是不是自己人）来弹「强制清理并继续」的确认框，只给一句字符串它没法做决定。
// Report 是调用方（cmd/launcher）经 Session.PortBlocked 给的、能直接进 JSON 的结论。
type PortBlockedError struct {
	Summary string
	Hint    string
	Report  any
}

func (e *PortBlockedError) Error() string { return e.Summary }

// logStopEngine 记下"这次停止走的是哪条路"（与 logLaunchEngine 对称）。
func (s *Session) logStopEngine(label string) {
	if s.Log != nil {
		s.Log.Info("[停止] 编排：%s", label)
	}
}

// runStopOrchestration 执行停止编排：调服务端自带的 Go CLI（dfolauncher stop）；
// 返回"这条编排是否真的成功执行完了"。
//
// 它与 stopFlow 分开，是因为前面那几步（结束客户端进程树、并发强杀服务端镜像名）都是**有副作用**
// 的强动作，必须只在真正停服时发生；编排选择本身则是纯调度，能独立验证。
//
// 没有回退路线（2026-10-05 业主决策）：CLI 不在、或它不支持 stop 子命令时，这里只留下一条
// 可执行的错误线索（去哪儿更新服务端程序），把收尾交给 stopFlow 里**不依赖任何外部程序**的
// 端口复核。为什么不在缺 CLI 时让整个停止失败：停止是"能把环境停下来"的
// 安全动作，宁可少做一次编排也不能因为程序缺失就停不下来。
func (s *Session) runStopOrchestration() bool {
	exe, ok := resolveOrchestrator(s.Root, "stop")
	if !ok {
		if s.Log != nil {
			s.Log.Warn("[停止] %v", missingOrchestratorError(s.Root, "stop"))
		}
		return false
	}
	s.logStopEngine(stopEngineGo)
	if err := s.runOrchestratorStop(exe); err == nil {
		return true
	} else if s.Log != nil {
		// 失败不算完：停止编排在"还有端口在监听"时本来就返回 1，交给下面的端口复核继续收尾。
		s.Log.Warn("[停止] 编排未完成停止（%v），继续按端口复核收尾", err)
	}
	return false
}

// runOrchestratorStop 执行 `dfolauncher stop --root <root>`。
//
// 超时预算见 stopScriptTimeout：CombinedOutput 会等到进程**以及继承了它 stdout 管道的所有
// 后代**退出，没有上限就等于把"能停下来"寄托在它永不挂死上。
// 非零退出（服务端 CLI 在"还有端口在监听"时返回 1）也算失败，由调用方转交兜底路径。
func (s *Session) runOrchestratorStop(exe string) error {
	ctx, cancel := context.WithTimeout(context.Background(), stopScriptTimeout)
	defer cancel()
	cmd := proc.CommandContext(ctx, exe, orchestratorStopArgs(s.Root)...)
	cmd.Dir = s.Root
	cmd.Env = os.Environ()
	out, err := cmd.CombinedOutput()
	s.forwardStopOutput(out)
	return err
}

// forwardStopOutput 把停止编排的输出逐行转进日志（统一的 [停止] 前缀）。
func (s *Session) forwardStopOutput(out []byte) {
	for _, line := range strings.Split(strings.TrimSpace(string(out)), "\n") {
		line = strings.TrimSpace(line)
		if line != "" && s.Log != nil {
			s.Log.Info("[停止] %s", line)
		}
	}
}

func fileExists(p string) bool {
	st, err := os.Stat(p)
	return err == nil && st.Mode().IsRegular()
}

// withEnv 把额外环境变量合并进基准环境：同名键以 extra 为准，且只保留一份。
//
// 为什么要去重：Windows 的环境变量名不区分大小写，而 os.Environ() 里可能已经存在
// 同名项（例如玩家自己在系统里设了 DFO_ODYSSEY_MODE）。若两份都塞给子进程，到底哪份
// 生效取决于系统实现 —— 这里显式删掉旧的，保证"启动器设置的模式"一定是生效的那份。
func withEnv(base, extra []string) []string {
	if len(extra) == 0 {
		return base
	}
	keys := make(map[string]bool, len(extra))
	for _, kv := range extra {
		if i := strings.IndexByte(kv, '='); i > 0 {
			keys[strings.ToUpper(kv[:i])] = true
		}
	}
	out := make([]string, 0, len(base)+len(extra))
	for _, kv := range base {
		name := kv
		if i := strings.IndexByte(kv, '='); i > 0 {
			name = kv[:i]
		}
		if keys[strings.ToUpper(name)] {
			continue
		}
		out = append(out, kv)
	}
	return append(out, extra...)
}

// orchestratorTailLines 是失败时带出来的编排输出行数（末尾 N 行）。
//
// 20 行足够看清"哪一步失败了"（服务端 CLI 的失败原因通常是 1~3 行），又不会把界面刷爆。
const orchestratorTailLines = 20

// orchestratorTailChars 是那几行原文的字符上限（防止一行超长的 JSON/堆栈把界面撑爆）。
const orchestratorTailChars = 4000

// orchestratorTailDetail 把编排程序输出的末尾若干行拼成一段"可以直接读"的失败原因。
//
// 2026-10-05 玩家真机（业主转来的截图）：启动器只打印了
//
//	启动失败：会话编排异常退出（尚未进入会话，CLI：…\dfolauncher.exe）：exit status 1
//
// 而 CLI 自己打印的原因（缺哪个文件、哪一步失败）被丢掉了 —— 玩家与我们都没有线索。
// 编排程序的每一行本来就实时进了日志，但**失败信息**（状态栏、弹窗、报错行）必须自带原文，
// 否则玩家不会想到去翻日志。
func orchestratorTailDetail(tail *proc.LineTail) string {
	lines := tail.Lines()
	if len(lines) == 0 {
		// 一个字都没输出就退出了：如实说明，免得看起来像"没采集"。
		return "\n\n编排程序没有任何输出就退出了（连失败原因都没打印）"
	}
	// 去掉首尾空行（编排程序的输出常以空行收尾）。
	for len(lines) > 0 && strings.TrimSpace(lines[0]) == "" {
		lines = lines[1:]
	}
	for len(lines) > 0 && strings.TrimSpace(lines[len(lines)-1]) == "" {
		lines = lines[:len(lines)-1]
	}
	if len(lines) == 0 {
		return "\n\n编排程序只输出了空行就退出了"
	}
	body := strings.Join(lines, "\n")
	note := ""
	if len(lines) == orchestratorTailLines {
		note = "（仅末尾这几行）"
	}
	if n := len([]rune(body)); n > orchestratorTailChars {
		runes := []rune(body)
		body = "…" + string(runes[n-orchestratorTailChars:])
		note = "（超长已截断，仅保留末尾）"
	}
	return fmt.Sprintf("\n\n编排输出末尾%s：\n%s", note, body)
}

// missingPrebuiltHint 在"会话编排尚未进入会话就失败"时补一句可执行的下一步。
//
// 为什么只在这几种情况下补：这些是能**看盘上有没有**就判定的（缺服务端程序 / 缺编排 CLI /
// 缺内层 PVF / 客户端没配），不猜；其余失败一律以编排程序自己的原文为准（原文已经带出来了），
// 不做二次解读 —— 猜错比不说更糟。
func missingPrebuiltHint(root string) string {
	if strings.TrimSpace(root) == "" {
		return ""
	}
	var hints []string
	if !serverbuild.ProgramPresent(root) {
		hints = append(hints, fmt.Sprintf("服务端程序 %s 不在盘上", serverbuild.ServerProgramPath(root)))
	}
	if exe, _, supports := OrchestratorProbe(root, "launch"); !supports {
		if exe == "" {
			hints = append(hints, "会话编排 CLI 不在盘上")
		} else {
			hints = append(hints, fmt.Sprintf("会话编排 CLI %s 不支持 launch 子命令（版本过旧）", exe))
		}
	}
	if !fileExists(filepath.Join(root, "server", "work", "dfo-lan", "configs", "pvf-default.json")) {
		hints = append(hints, "服务端配置 server/work/dfo-lan/configs/pvf-default.json 不在盘上")
	}
	if len(hints) == 0 {
		return ""
	}
	return "\n\n可能的原因（看盘上判定的，仅供参考）：" + strings.Join(hints, "；") +
		" —— 点「开始游戏」会自动补齐这些文件（不编译）；仍失败请看上方编排输出原文。"
}

// startupErrorDetail 从最近一次运行目录中提取服务端/编排脚本的错误尾部，
// 让"启动失败"直接带出可读原因（而不是丢给用户一个目录路径）。
func (s *Session) startupErrorDetail() string {
	dir := newestRunDir(filepath.Join(s.Root, "server", "work", "dfo-lan", "runtime"))
	if dir == "" {
		return ""
	}
	for _, name := range []string{"gateway.err", "helper.err"} {
		if text := tailFile(filepath.Join(dir, name), 8); text != "" {
			return fmt.Sprintf("\n\n最近一次运行日志（%s）：\n%s", name, text)
		}
	}
	return ""
}

// sessionLogDetail 是失败文案里带出的会话日志行数（与 startupErrorDetail 同一口径）。
const sessionLogDetail = 8

// sessionLogDetailSince 取回"**本次启动之后**才出现的会话目录"里 gateway.err / helper.err 的末尾若干行。
//
// 与 startupErrorDetail 的差别只有一条，但很关键：startupErrorDetail 取的是"最新的 roles_*"，
// 它用在"编排已经宣告进入会话"的分支里 —— 那一刻本次目录必然已经存在。而"尚未进入会话就失败"
// 这一支完全可能是编排在预检/拉网关阶段就退出：那时盘上最新的目录可能是**上一次会话**留下的，
// 把它的日志挂到这次失败上比不挂更糟（会把人指向错误的方向）。所以这里要求目录的修改时间晚于
// since（本次拉起编排程序之前取的时刻）—— 会话目录是编排程序为本次会话新建的，它的新建/写入
// 必然发生在 since 之后；旧目录一律取不到，宁可少说也不猜。
//
// 只在这两个文件里找原因：网关（wireprobe）的失败只写 gateway.err，编排程序自己的补充信息在
// helper.err。两者都没有就如实返回空串（调用方原样显示编排程序的输出）。
func sessionLogDetailSince(root string, since time.Time) string {
	base := filepath.Join(root, "server", "work", "dfo-lan", "runtime")
	entries, err := os.ReadDir(base)
	if err != nil {
		return ""
	}
	newestName, newestTime := "", time.Time{}
	for _, e := range entries {
		if !e.IsDir() || !strings.HasPrefix(e.Name(), "roles_") {
			continue
		}
		info, err := e.Info()
		if err != nil || !info.ModTime().After(since) {
			continue
		}
		if info.ModTime().After(newestTime) {
			newestTime, newestName = info.ModTime(), e.Name()
		}
	}
	if newestName == "" {
		return ""
	}
	dir := filepath.Join(base, newestName)
	for _, name := range []string{"gateway.err", "helper.err"} {
		if text := tailFile(filepath.Join(dir, name), sessionLogDetail); text != "" {
			return fmt.Sprintf("\n\n本次会话日志（%s\\%s）末尾：\n%s", newestName, name, text)
		}
	}
	return ""
}

// newestRunDir 返回 base 下修改时间最新的 roles_* 运行目录
// （编排程序每次启动按 tag 新建一个，命名形如 roles_..._next37）。
func newestRunDir(base string) string {
	entries, err := os.ReadDir(base)
	if err != nil {
		return ""
	}
	newestName, newestTime := "", time.Time{}
	for _, e := range entries {
		if !e.IsDir() || !strings.HasPrefix(e.Name(), "roles_") {
			continue
		}
		info, err := e.Info()
		if err != nil {
			continue
		}
		if info.ModTime().After(newestTime) {
			newestTime = info.ModTime()
			newestName = e.Name()
		}
	}
	if newestName == "" {
		return ""
	}
	return filepath.Join(base, newestName)
}

// tailFile 读取文件末尾 n 行（最多读取尾部 8KB）。
func tailFile(path string, n int) string {
	f, err := os.Open(path)
	if err != nil {
		return ""
	}
	defer f.Close()
	st, err := f.Stat()
	if err != nil || st.Size() == 0 {
		return ""
	}
	const maxRead = 8192
	offset := st.Size() - maxRead
	if offset < 0 {
		offset = 0
	}
	buf := make([]byte, st.Size()-offset)
	if _, err := f.ReadAt(buf, offset); err != nil {
		return ""
	}
	lines := strings.Split(strings.TrimRight(string(buf), "\r\n"), "\n")
	if len(lines) > n {
		lines = lines[len(lines)-n:]
	}
	return strings.Join(lines, "\n")
}

func firstLine(s string) string {
	if i := strings.IndexByte(s, '\n'); i >= 0 {
		return s[:i]
	}
	return s
}

// statusTailChars 是状态栏里那行失败文案的字符上限。
//
// 为什么状态栏也要带编排输出：2026-10-05 玩家真机截图里，界面只有"启动失败：会话编排异常退出：
// exit status 1"这一行 —— 玩家不会想到去翻日志面板。状态栏只放得下一两行，所以这里给足
// 800 字符（约两行）+ 关键几行原文，完整原文仍在日志面板里。
const statusTailChars = 800

// failedStatusText 生成"状态栏里那一行"的失败文案：摘要 + 编排输出末尾若干行原文。
//
// 只取末尾**非空**行里的最后两条：第一行是摘要（保持既有"启动失败：…"的样子，界面与既有
// 测试都按它做判据），后面紧跟编排程序自己打印的原因。
func failedStatusText(err error) string {
	if err == nil {
		return ""
	}
	summary := firstLine(err.Error())
	all := strings.Split(err.Error(), "\n")
	var tail []string
	for i := len(all) - 1; i >= 0 && len(tail) < 2; i-- {
		t := strings.TrimSpace(all[i])
		if t == "" || strings.Contains(summary, t) {
			continue
		}
		tail = append([]string{t}, tail...)
	}
	text := summary
	if len(tail) > 0 {
		text = summary + " —— " + strings.Join(tail, " / ")
	}
	if n := len([]rune(text)); n > statusTailChars {
		text = string([]rune(text)[:statusTailChars]) + "…"
	}
	return text
}
