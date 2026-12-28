// Package proc 提供带隐藏窗口的子进程执行，以及按进程名反查 PID。
// GUI 子系统程序调用 netstat/tasklist 等控制台命令时，默认会闪出黑框，
// 这里统一加上 CREATE_NO_WINDOW + HideWindow；
// FindByName 走一次性进程快照（不依赖 tasklist，权限要求更低）。
//
// 波及范围不止"直接子进程"：CREATE_NO_WINDOW 让子进程**根本没有控制台**，
// 于是它再派生的孙进程（例如 Python 脚本里的 pg_ctl.exe / probe.exe）也拿不到控制台
// —— 2026-10-04 实测确认：孙进程 GetConsoleWindow()=0，整条后代链都不会出现黑框。
package proc

import (
	"bytes"
	"context"
	"fmt"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"
	"unsafe"

	"golang.org/x/sys/windows"
)

// createNoWindow = CREATE_NO_WINDOW：为控制台程序创建"没有控制台"的进程
// （不是"创建后隐藏"，而是压根不分配控制台）。
const createNoWindow = 0x08000000

// Hide 给任意 *exec.Cmd 补上"绝不显示控制台窗口"的进程属性，返回同一个 cmd 便于链式书写。
//
// 为什么单独暴露：Command/CommandContext 只覆盖"由本包构造命令"的路径；有些地方必须先
// exec.Command*（例如 probe 自检、go build、GM 侧拉起 pg_ctl）再逐项配置 stdout/env —— 那些
// 地方漏一次，玩家就会看到一个黑框，而且 go build 那种会**在整个编译期间一直挂着**。
// 新加子进程一律用本函数（或直接用 Command/CommandContext）。
func Hide(cmd *exec.Cmd) *exec.Cmd {
	if cmd == nil {
		return cmd
	}
	cmd.SysProcAttr = &syscall.SysProcAttr{
		HideWindow:    true,
		CreationFlags: createNoWindow,
	}
	return cmd
}

// Command 构造一个隐藏窗口的命令。
func Command(name string, args ...string) *exec.Cmd {
	return Hide(exec.Command(name, args...))
}

// CommandContext 同 Command，但绑定取消/超时。
func CommandContext(ctx context.Context, name string, args ...string) *exec.Cmd {
	return Hide(exec.CommandContext(ctx, name, args...))
}

// LineWriter 把写入内容按行转发给回调（子进程输出 → 日志总线），
// 同时完整留存输出供后续解析。
type LineWriter struct {
	mu   sync.Mutex
	rest []byte
	buf  bytes.Buffer
	fn   func(string)
}

// NewLineWriter 创建按行转发的 writer；fn 为 nil 时只留存不转发。
func NewLineWriter(fn func(string)) *LineWriter {
	return &LineWriter{fn: fn}
}

func (w *LineWriter) Write(p []byte) (int, error) {
	w.mu.Lock()
	defer w.mu.Unlock()
	w.buf.Write(p)
	w.rest = append(w.rest, p...)
	for {
		i := bytes.IndexByte(w.rest, '\n')
		if i < 0 {
			break
		}
		line := strings.TrimRight(string(w.rest[:i]), "\r")
		w.rest = w.rest[i+1:]
		if line != "" && w.fn != nil {
			w.fn(line)
		}
	}
	return len(p), nil
}

// Flush 转发最后一段没有换行结尾的输出。
func (w *LineWriter) Flush() {
	w.mu.Lock()
	defer w.mu.Unlock()
	rest := strings.TrimRight(string(w.rest), "\r\n")
	w.rest = nil
	if rest != "" && w.fn != nil {
		w.fn(rest)
	}
}

// String 返回至今为止的完整输出。
func (w *LineWriter) String() string {
	w.mu.Lock()
	defer w.mu.Unlock()
	return w.buf.String()
}

// LineTail 是"只保留最后 n 行"的环形缓冲，用来在子进程失败时带出**它自己打印的原因**。
//
// 为什么单独立一个类型（2026-10-05 玩家真机）：会话编排 CLI 以 exit 1 退出时，玩家侧只看到
// "会话编排异常退出：exit status 1" —— 它自己打印的失败原因（缺哪个文件、哪个步骤失败）
// 全被丢掉了，玩家和我们都没有可执行的线索。有了它，失败信息里能附上末尾若干行原文。
//
// 为什么保留"末尾"而不是全部：编排程序的输出可能有成百上千行（客户端日志、网关日志），
// 而失败原因总在最后。全量塞进错误里会把界面与日志刷爆；末尾 20 行足够看清是什么失败了。
//
// 并发：Write 由子进程输出的读取方调用，Lines 在 cmd.Wait 之后（done 收口之后）调用，
// 中间有 happens-before；仍加锁，避免"以后有人在别处读"时踩数据竞争。
type LineTail struct {
	mu    sync.Mutex
	n     int
	lines []string
	start int // lines 里最旧一行的下标（环）
	count int // 已保存的行数（<= n）
}

// NewLineTail 创建只保留最后 n 行的缓冲（n <= 0 时按 1 行处理）。
func NewLineTail(n int) *LineTail {
	if n <= 0 {
		n = 1
	}
	return &LineTail{n: n, lines: make([]string, n)}
}

// Add 追加一行（空行也保留：失败原因的上下文常常靠空行分段）。
func (t *LineTail) Add(line string) {
	if t == nil {
		return
	}
	t.mu.Lock()
	defer t.mu.Unlock()
	t.lines[(t.start+t.count)%t.n] = line
	if t.count < t.n {
		t.count++
		return
	}
	t.start = (t.start + 1) % t.n
}

// Lines 返回已保存的行（从最旧到最新）的副本；没有内容时返回 nil。
func (t *LineTail) Lines() []string {
	if t == nil {
		return nil
	}
	t.mu.Lock()
	defer t.mu.Unlock()
	if t.count == 0 {
		return nil
	}
	out := make([]string, 0, t.count)
	for i := 0; i < t.count; i++ {
		out = append(out, t.lines[(t.start+i)%t.n])
	}
	return out
}

// FindByName 返回可执行文件名与 name 匹配（大小写不敏感，需含扩展名）的进程 PID 列表。
// 用于确认"游戏客户端到底有没有被拉起来"；受限权限下可能取不到，返回空列表由调用方降级处理。
func FindByName(name string) []int {
	snap, err := windows.CreateToolhelp32Snapshot(windows.TH32CS_SNAPPROCESS, 0)
	if err != nil {
		return nil
	}
	defer windows.CloseHandle(snap)

	entry := windows.ProcessEntry32{Size: uint32(unsafe.Sizeof(windows.ProcessEntry32{}))}
	var pids []int
	for err := windows.Process32First(snap, &entry); err == nil; err = windows.Process32Next(snap, &entry) {
		if strings.EqualFold(windows.UTF16ToString(entry.ExeFile[:]), name) {
			pids = append(pids, int(entry.ProcessID))
		}
	}
	return pids
}

// Terminate 强制结束指定 PID。
// 用于关闭"启动器自己拉起的客户端"：这类进程不在 probe 的 Job 对象里，
// stop_environment.py 也只清理 probe/wireprobe，不会替我们收尾。
func Terminate(pid int) error {
	if pid <= 0 {
		return fmt.Errorf("无效的进程号：%d", pid)
	}
	h, err := windows.OpenProcess(windows.PROCESS_TERMINATE, false, uint32(pid))
	if err != nil {
		return err
	}
	defer windows.CloseHandle(h)
	return windows.TerminateProcess(h, 1)
}

// processAlive 报告 PID 对应进程是否仍在运行（打不开句柄通常意味着已退出）。
func processAlive(pid int) bool {
	h, err := windows.OpenProcess(windows.PROCESS_QUERY_LIMITED_INFORMATION, false, uint32(pid))
	if err != nil {
		return false
	}
	defer windows.CloseHandle(h)
	var code uint32
	if err := windows.GetExitCodeProcess(h, &code); err != nil {
		return true
	}
	return code == 259 // STILL_ACTIVE
}

// WatchExit 打开 pid 的进程句柄并等待它退出；进程已退出/不存在时立即返回 true。
//
// 为什么不用"轮询 FindByName"：轮询的响应时间由轮询间隔决定（我们原来是 300ms 一轮、
// 再连续确认 1.2 秒），玩家关掉游戏后要等 1.5 秒以上才看到停服动作。
// 这里改为对进程句柄做内核级等待（WaitForSingleObject）：进程一结束，内核**立刻**唤醒，
// 延迟只有调度开销（毫秒级），于是"一关就停"成为可能。
//
// 语义注意（调用方必须知道）：
//   - 句柄在打开那一刻被**固定**住。若目标进程在此期间退出、且 PID 被系统复用给了新进程，
//     本等待**不会**被新进程影响（这正是我们要的：判定的是"我们启动的那个客户端"）。
//     但也意味着它**不感知客户端重启** —— 若玩家重开游戏，需要调用方重新 WatchExit。
//   - 拿不到句柄（权限不足 / 进程已被回收）时返回 true，让调用方按"已退出"处理。
func WatchExit(pid int) bool {
	if pid <= 0 {
		return true
	}
	// SYNCHRONIZE 是等待所必需的最小权限，比 PROCESS_QUERY_LIMITED_INFORMATION 更易获得。
	h, err := windows.OpenProcess(windows.SYNCHRONIZE, false, uint32(pid))
	if err != nil {
		return true
	}
	defer windows.CloseHandle(h)
	if _, err := windows.WaitForSingleObject(h, windows.INFINITE); err != nil {
		// 等待本身出错（极少见）：按已退出处理，让调用方走停服
		return true
	}
	return true
}

// WatchExitTimeout 同 WatchExit，但在 timeout 内没等到退出时返回 false。
// 用于需要周期性 regain 控制权的调用方（例如顺便响应取消信号）。
func WatchExitTimeout(pid int, timeout time.Duration) bool {
	if pid <= 0 {
		return true
	}
	h, err := windows.OpenProcess(windows.SYNCHRONIZE, false, uint32(pid))
	if err != nil {
		return true
	}
	defer windows.CloseHandle(h)
	ms := uint32(timeout / time.Millisecond)
	if ms == 0 {
		ms = 1
	}
	ev, err := windows.WaitForSingleObject(h, ms)
	if err != nil {
		return true
	}
	return ev != uint32(windows.WAIT_TIMEOUT)
}

// ExitWaiter 对某个 PID 做"一次性打开句柄 + 反复等待"的封装。
//
// 为什么不直接在循环里调 WatchExitTimeout：每次 WatchExitTimeout 都要 OpenProcess 一次，
// 而且**重新打开句柄会丢失"我等的就是那个进程"的语义** —— 期间 PID 若被复用，等待对象
// 就变成了另一个进程。这里打开一次、复用同一个句柄，语义严格对齐"我们启动的那个客户端"。
type ExitWaiter struct {
	handle windows.Handle
	failed bool
}

// NewExitWaiter 为 pid 建立等待器。pid 无效或拿不到句柄时返回一个"永远认为已退出"的对象。
func NewExitWaiter(pid int) *ExitWaiter {
	if pid <= 0 {
		return &ExitWaiter{failed: true}
	}
	h, err := windows.OpenProcess(windows.SYNCHRONIZE, false, uint32(pid))
	if err != nil {
		return &ExitWaiter{failed: true}
	}
	return &ExitWaiter{handle: h}
}

// Wait 最多阻塞 timeout；返回 true 表示进程已退出（或本等待器不可用）。
func (w *ExitWaiter) Wait(timeout time.Duration) bool {
	if w == nil || w.failed {
		return true
	}
	ms := uint32(timeout / time.Millisecond)
	if ms == 0 {
		ms = 1
	}
	ev, err := windows.WaitForSingleObject(w.handle, ms)
	if err != nil {
		return true
	}
	return ev != uint32(windows.WAIT_TIMEOUT)
}

// Close 释放句柄；可重复调用。
func (w *ExitWaiter) Close() {
	if w == nil || w.handle == 0 {
		return
	}
	windows.CloseHandle(w.handle)
	w.handle = 0
	w.failed = true
}

// AlreadyGone 报告建立等待器时目标是否已不可等待（即视为已退出）。
func (w *ExitWaiter) AlreadyGone() bool {
	return w == nil || w.failed
}

// KillByNames 并发结束多个镜像名的进程，返回实际发出过结束请求的名字。
//
// 为什么要并发：`taskkill /F /IM <name>` 单个调用约 240ms（实测），即使目标进程根本
// 不存在也要花这些时间起进程、等它返回。停服时要处理的服务端/probe 镜像名有 6 个，
// 串行就是约 1.4 秒 —— 这是停止流程里最大的一块纯等待。
//
// 语义与「逐个 taskkill」完全一致（都是 /F 强杀同名全部进程），只是把它们同时发出去；
// 因此调用方（stop_environment.py）随后再做同样的 taskkill 会全部变成空操作并快速返回。
func KillByNames(names ...string) []string {
	if len(names) == 0 {
		return nil
	}
	var (
		mu  sync.Mutex
		wg  sync.WaitGroup
		hit []string
	)
	wg.Add(len(names))
	for _, name := range names {
		go func(n string) {
			defer wg.Done()
			if len(FindByName(n)) == 0 {
				return // 进程不存在：不必起 taskkill，省下约 240ms
			}
			// 忽略错误：结束失败（权限/已退出）不是致命问题，后面还有停止脚本与端口复核兜底
			if err := Command("taskkill", "/F", "/IM", n).Run(); err != nil {
				return
			}
			mu.Lock()
			hit = append(hit, n)
			mu.Unlock()
		}(name)
	}
	wg.Wait()
	return hit
}

// KillTree 结束指定进程**及其子进程**。
//
// 为什么需要它：游戏客户端会派生 CEF.exe（内嵌浏览器，常有多个）与 BlackCipher64.aes（反作弊）。
// probe 路径把这些进程一起挂进 Job 对象（KILL_ON_JOB_CLOSE），所以 probe 一退出整棵树都没了；
// 而兼容模式直接拉起的客户端不在任何 Job 里，只结束主进程会留下这些子进程残留
// （表现为任务管理器里残留的 CEF.exe / BlackCipher，进而影响下次启动）。
func KillTree(pid int) error {
	if pid <= 0 {
		return fmt.Errorf("无效的进程号：%d", pid)
	}
	// taskkill /T 连子进程一起结束；它的返回码不重要，之后以"进程是否真的没了"为准
	_ = Command("taskkill", "/F", "/T", "/PID", strconv.Itoa(pid)).Run()
	if !processAlive(pid) {
		return nil
	}
	// 兜底：至少把主进程结束掉
	return Terminate(pid)
}

// 卷类型常量（winbase.h）。
const (
	driveUnknown   = 0
	driveNoRootDir = 1
	driveRemovable = 2
	driveFixed     = 3
	driveRemote    = 4
	driveCDROM     = 5
	driveRAM       = 6
)

var procGetDriveType = windows.NewLazySystemDLL("kernel32.dll").NewProc("GetDriveTypeW")

// VolumeKind 返回路径所在卷的类型（本地固定盘 / 可移动盘 / 网络驱动器…）。
//
// 用途：解释"为什么某个进程看不到客户端目录"——提权进程通常看不到
// 用户登录会话里用 net use 映射的网络驱动器。
func VolumeKind(path string) string {
	vol := filepath.VolumeName(path)
	if vol == "" {
		return "未知（无盘符）"
	}
	if strings.HasPrefix(vol, `\\`) {
		return "网络（UNC 路径）"
	}
	p, err := windows.UTF16PtrFromString(vol + `\`)
	if err != nil {
		return "未知"
	}
	t, _, _ := procGetDriveType.Call(uintptr(unsafe.Pointer(p)))
	switch t {
	case driveFixed:
		return "本地固定盘"
	case driveRemovable:
		return "可移动盘"
	case driveRemote:
		return "网络驱动器（映射）"
	case driveCDROM:
		return "光驱"
	case driveRAM:
		return "内存盘"
	case driveUnknown:
		return "未知"
	case driveNoRootDir:
		return "无根目录"
	default:
		return fmt.Sprintf("未知（%d）", t)
	}
}
