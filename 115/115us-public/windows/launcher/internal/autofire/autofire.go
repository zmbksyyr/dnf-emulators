package autofire

import (
	"fmt"
	"runtime"
	"strings"
	"sync"
	"sync/atomic"
	"time"
	"unsafe"

	"golang.org/x/sys/windows"
)

const (
	inputKeyboard     = 1
	keyeventfExtended = 0x0001
	keyeventfKeyup    = 0x0002
	keyeventfScancode = 0x0008

	wmKeyDown    = 0x0100
	wmKeyUp      = 0x0101
	wmSysKeyDown = 0x0104
	wmSysKeyUp   = 0x0105
	wmHotkey     = 0x0312
	wmQuit       = 0x0012

	// 总开关热键的 RegisterHotKey id，以及"重新注册热键"的自定义线程消息。
	hotkeyIDMaster    = 1
	wmAppReloadHotkey = 0x8001 // WM_APP + 1

	whKeyboardLL  = 13
	llkhfInjected = 0x00000010

	th32csSnapProcess = 0x00000002
	pmRemove          = 0x0001

	// holdGrace 是「松开确认窗口」：收到抬起事件后等这么久仍没有新的按下，
	// 才认定真的松开。键盘自动重复、触点抖动、游戏短暂释放按键都不会打断连发。
	holdGrace = 150 * time.Millisecond

	// tickInterval 是发送循环的节拍；最小间隔 10ms，2ms 轮询足够精确。
	tickInterval = 2 * time.Millisecond

	// targetScanInterval 是目标进程集合的刷新间隔。
	targetScanInterval = 500 * time.Millisecond
)

var (
	user32   = windows.NewLazySystemDLL("user32.dll")
	kernel32 = windows.NewLazySystemDLL("kernel32.dll")
	winmm    = windows.NewLazySystemDLL("winmm.dll")

	procSendInput           = user32.NewProc("SendInput")
	procMapVirtualKey       = user32.NewProc("MapVirtualKeyW")
	procGetForeground       = user32.NewProc("GetForegroundWindow")
	procGetWindowPid        = user32.NewProc("GetWindowThreadProcessId")
	procSetWindowsHookEx    = user32.NewProc("SetWindowsHookExW")
	procUnhookWindowsHookEx = user32.NewProc("UnhookWindowsHookEx")
	procCallNextHookEx      = user32.NewProc("CallNextHookEx")
	procGetMessage          = user32.NewProc("GetMessageW")
	procPeekMessage         = user32.NewProc("PeekMessageW")
	procPostThreadMessage   = user32.NewProc("PostThreadMessageW")
	procRegisterHotKey      = user32.NewProc("RegisterHotKey")
	procUnregisterHotKey    = user32.NewProc("UnregisterHotKey")

	procGetModuleHandle = kernel32.NewProc("GetModuleHandleW")
	procCreateSnapshot  = kernel32.NewProc("CreateToolhelp32Snapshot")
	procProcess32First  = kernel32.NewProc("Process32FirstW")
	procProcess32Next   = kernel32.NewProc("Process32NextW")
	procCloseHandle     = kernel32.NewProc("CloseHandle")

	procTimeBeginPeriod = winmm.NewProc("timeBeginPeriod")
	procTimeEndPeriod   = winmm.NewProc("timeEndPeriod")

	procBeep = kernel32.NewProc("Beep")
)

// beepOn / beepOff 是开关连发的提示音（在不同音高上区分开/关）。
// Beep 会阻塞调用线程，因此放到独立 goroutine 里执行。
func beepTone(freq uintptr) {
	go func() { _, _, _ = procBeep.Call(freq, 120) }()
}

// ---------- Win32 结构 ----------

type keyboardInput struct {
	wVk         uint16
	wScan       uint16
	dwFlags     uint32
	time        uint32
	dwExtraInfo uintptr
}

type input struct {
	typ  uint32
	pad  uint32
	ki   keyboardInput
	pad2 [8]byte // union 由 MOUSEINPUT 定尺寸（x64 下 sizeof(INPUT) = 40）
}

type kbdLLHookStruct struct {
	vkCode      uint32
	scanCode    uint32
	flags       uint32
	time        uint32
	dwExtraInfo uintptr
}

type msgT struct {
	hwnd    uintptr
	message uint32
	wParam  uintptr
	lParam  uintptr
	time    uint32
	pt      struct{ x, y int32 }
}

type processEntry32 struct {
	dwSize              uint32
	cntUsage            uint32
	th32ProcessID       uint32
	th32DefaultHeapID   uintptr
	th32ModuleID        uint32
	cntThreads          uint32
	th32ParentProcessID uint32
	pcPriClassBase      int32
	dwFlags             uint32
	szExeFile           [260]uint16
}

// ptrFromUintptr 把 Win32 回调里的裸地址转成指针。
// 这样写（而不是直接 unsafe.Pointer(p)）是为了让 go vet 保持干净。
func ptrFromUintptr(p uintptr) unsafe.Pointer {
	return *(*unsafe.Pointer)(unsafe.Pointer(&p))
}

// ---------- 引擎 ----------

// LogFunc 接收日志（level 为 info / warn）。
type LogFunc func(level, format string, args ...any)

type entryState struct {
	held      atomic.Bool  // 物理按键处于按下（含抖动容忍）
	releaseAt atomic.Int64 // 松开确认截止（UnixNano，0 表示无待确认）
	taps      atomic.Int64 // 已连发 / 已触发次数
	lastTap   atomic.Int64 // 上次连发时刻（UnixNano）
	lastLogAt atomic.Int64 // 日志节流（UnixMilli）
}

// comboStep 是预解析好的一步（避免播放时反复解析键名）。
type comboStep struct {
	vk     uint16
	holdMs int
	gapMs  int
}

// comboPlan 是一套「一键连招 / 一键搓招」的运行计划。
type comboPlan struct {
	steps []comboStep
	busy  atomic.Bool // 防重入：播放期间忽略新的触发
}

type snapshot struct {
	entries []Entry
	vks     []uint16 // rapid：连发键
	trigs   []uint16 // combo：触发键
	states  []*entryState
	plans   []*comboPlan
	mute    bool
}

// entryLabel 是条目的显示名（状态与日志用）：连发键或触发键。
func entryLabel(en Entry) string {
	if en.Type == TypeCombo {
		if en.Trigger != "" {
			return en.Trigger
		}
		return "(连招)"
	}
	return en.Key
}

// Engine 是连发引擎（进程内单实例）。
type Engine struct {
	logf LogFunc

	mu         sync.Mutex
	cfg        Config
	snap       atomic.Pointer[snapshot]
	running    bool
	hook       uintptr
	msgTID     uint32
	targetPids map[uint32]bool
	stopCh     chan struct{}
	doneCh     chan struct{}

	foreground atomic.Bool
	masterOn   atomic.Bool // 连发功能总开关（热键或界面切换）
	synthSeen  atomic.Int64
}

// New 创建引擎（不启动）。
func New(logf LogFunc) *Engine {
	if logf == nil {
		logf = func(string, string, ...any) {}
	}
	e := &Engine{logf: logf, cfg: DefaultConfig(), targetPids: map[uint32]bool{}}
	e.setSnapshot(e.cfg)
	return e
}

// Running 报告引擎是否在运行。
func (e *Engine) Running() bool {
	e.mu.Lock()
	defer e.mu.Unlock()
	return e.running
}

// Start 应用配置并开始监听/连发；已在运行时等同于 Update。
func (e *Engine) Start(cfg Config) error {
	cfg.normalize()
	if err := cfg.Validate(); err != nil {
		return err
	}
	if e.Running() {
		e.Update(cfg)
		return nil
	}

	e.mu.Lock()
	e.cfg = cfg
	e.mu.Unlock()
	e.setSnapshot(cfg)

	// 总开关的初始状态 = 配置里的启用状态
	e.masterOn.Store(cfg.Enabled)

	if err := e.startListener(); err != nil {
		return err
	}
	procTimeBeginPeriod.Call(1)

	e.mu.Lock()
	e.stopCh = make(chan struct{})
	e.doneCh = make(chan struct{})
	e.running = true
	stopCh, doneCh := e.stopCh, e.doneCh
	e.mu.Unlock()

	go e.loop(stopCh, doneCh)
	e.logf("info", "连发已启用（仅在这些进程前台时生效：%s）", strings.Join(cfg.Targets, ", "))
	return nil
}

// Update 热更新配置（运行中调用）；总开关热键变化时会让监听线程重新注册。
func (e *Engine) Update(cfg Config) {
	cfg.normalize()
	e.mu.Lock()
	old := e.cfg
	e.cfg = cfg
	tid := e.msgTID
	e.mu.Unlock()
	e.setSnapshot(cfg)
	if tid != 0 && !strings.EqualFold(old.Hotkey, cfg.Hotkey) {
		procPostThreadMessage.Call(uintptr(tid), wmAppReloadHotkey, 0, 0)
	}
}

// SetMaster 切换连发功能总开关（界面按钮与热键共用）。
func (e *Engine) SetMaster(on bool) {
	e.setMaster(on, true)
}

// setMaster 切换总开关；sound 为真时按静音设置决定是否发提示音。
func (e *Engine) setMaster(on bool, sound bool) {
	if e.masterOn.Swap(on) == on {
		return
	}
	if sound && !e.muted() {
		if on {
			beepTone(880) // 开：高音
		} else {
			beepTone(587) // 关：低音
		}
	}
	if on {
		e.logf("info", "连发已打开（按总开关热键可关闭）")
	} else {
		e.logf("info", "连发已关闭（按总开关热键可打开）")
	}
}

func (e *Engine) muted() bool {
	snap := e.snap.Load()
	return snap != nil && snap.mute
}

// Stop 停止连发并卸载键盘钩子。
func (e *Engine) Stop() {
	e.mu.Lock()
	if !e.running {
		e.mu.Unlock()
		return
	}
	e.running = false
	stopCh, doneCh, tid := e.stopCh, e.doneCh, e.msgTID
	e.mu.Unlock()

	close(stopCh)
	<-doneCh
	if tid != 0 {
		procPostThreadMessage.Call(uintptr(tid), wmQuit, 0, 0)
	}
	procTimeEndPeriod.Call(1)
	e.logf("info", "连发已停用")
}

// Config 返回当前配置副本。
func (e *Engine) Config() Config {
	e.mu.Lock()
	defer e.mu.Unlock()
	return e.cfg
}

// State 汇总运行状态供界面显示。
func (e *Engine) State() State {
	e.mu.Lock()
	cfg := e.cfg
	running := e.running
	e.mu.Unlock()

	st := State{
		Enabled:    cfg.Enabled,
		Master:     e.masterOn.Load(),
		Running:    running,
		Foreground: e.foreground.Load(),
		Targets:    cfg.Targets,
		Hotkey:     cfg.Hotkey,
		Taps:       map[string]int64{},
	}
	if snap := e.snap.Load(); snap != nil {
		for i, en := range snap.entries {
			if i >= len(snap.states) {
				break
			}
			st.Taps[entryLabel(en)] = snap.states[i].taps.Load()
		}
	}
	return st
}

// State 是给界面用的运行状态。
type State struct {
	Enabled    bool             `json:"enabled"`  // 配置里的启用值（下次启动是否自动开启）
	Master     bool             `json:"master"`   // 运行时总开关（热键/界面即时切换）
	Running    bool             `json:"running"`  // 引擎是否在监听
	Foreground bool             `json:"foreground"`
	Hotkey     string           `json:"hotkey"`
	Targets    []string         `json:"targets"`
	Taps       map[string]int64 `json:"taps"`
}

// ---------- 内部：快照 ----------

func (e *Engine) setSnapshot(cfg Config) {
	prev := e.snap.Load()
	snap := &snapshot{
		entries: cfg.Entries,
		vks:     make([]uint16, len(cfg.Entries)),
		trigs:   make([]uint16, len(cfg.Entries)),
		states:  make([]*entryState, len(cfg.Entries)),
		plans:   make([]*comboPlan, len(cfg.Entries)),
		mute:    cfg.Mute,
	}
	taps := map[string]int64{}
	if prev != nil {
		for i, en := range prev.entries {
			if i < len(prev.states) {
				taps[entryLabel(en)] = prev.states[i].taps.Load()
			}
		}
	}
	for i, en := range cfg.Entries {
		snap.states[i] = &entryState{}
		if en.Type == TypeCombo {
			snap.trigs[i], _ = ParseKey(en.Trigger)
			plan := &comboPlan{}
			for _, st := range en.Steps {
				vk, err := ParseKey(st.Key)
				if err != nil {
					continue
				}
				plan.steps = append(plan.steps, comboStep{vk: vk, holdMs: st.HoldMs, gapMs: st.GapMs})
			}
			snap.plans[i] = plan
		} else {
			snap.vks[i], _ = ParseKey(en.Key)
		}
		if v, ok := taps[entryLabel(en)]; ok {
			snap.states[i].taps.Store(v)
		}
	}
	e.snap.Store(snap)
}

// ---------- 内部：监听 ----------

var hookOwner *Engine

var hookProc = windows.NewCallback(func(nCode, wParam, lParam uintptr) uintptr {
	if nCode == 0 {
		if e := hookOwner; e != nil {
			kb := (*kbdLLHookStruct)(ptrFromUintptr(lParam))
			m := uint32(wParam)
			e.onKey(uint16(kb.vkCode), m == wmKeyDown || m == wmSysKeyDown, kb.flags&llkhfInjected != 0)
		}
	}
	r, _, _ := procCallNextHookEx.Call(0, nCode, wParam, lParam)
	return r
})

// onKey 处理键盘钩子事件。合成事件（我们自己发出的键）必须过滤掉，
// 否则「按住该键连发该键」会自激：注入的按键会把 held 一直刷新。
func (e *Engine) onKey(vk uint16, down, injected bool) {
	if injected {
		e.synthSeen.Add(1)
		return
	}
	snap := e.snap.Load()
	if snap == nil {
		return
	}
	for i, en := range snap.entries {
		if !en.Enabled {
			continue
		}
		if en.Type == TypeCombo {
			// 触发键按下（边沿）→ 播放一整串
			if snap.trigs[i] != 0 && vk == snap.trigs[i] && down {
				e.startCombo(snap, i)
			}
			continue
		}
		if vk != snap.vks[i] {
			continue
		}
		if down {
			snap.states[i].releaseAt.Store(0)
			if snap.states[i].held.CompareAndSwap(false, true) {
				// 「按住连发」按下很频繁，日志做节流，避免刷屏
				e.logThrottled(snap.states[i], "连发开始：%s", KeyName(snap.vks[i]))
			}
		} else {
			snap.states[i].releaseAt.Store(time.Now().Add(holdGrace).UnixNano())
		}
	}
}

// registerMasterHotkey 注册/重注册总开关热键。
// 用 RegisterHotKey 而不是键盘钩子：该键被本进程独占，游戏收不到它，
// 因此不会误触发游戏里同名的功能键（也不会被注入过滤之类的问题干扰）。
func (e *Engine) registerMasterHotkey() {
	procUnregisterHotKey.Call(0, hotkeyIDMaster)
	cfg := e.Config()
	vk, err := ParseKey(cfg.Hotkey)
	if err != nil {
		e.logf("warn", "总开关热键 %q 无效，已跳过注册：%v", cfg.Hotkey, err)
		return
	}
	if r, _, callErr := procRegisterHotKey.Call(0, hotkeyIDMaster, 0, uintptr(vk)); r == 0 {
		e.logf("warn", "总开关热键 %s 注册失败（可能被其它程序占用）——请在「扩展」页换一个键：%v", KeyName(vk), callErr)
		return
	}
	e.logf("info", "连发总开关热键：%s（按一下开、再按一下关）", KeyName(vk))
}

// startCombo 播放一次「一键连招 / 一键搓招」。
//
//   - 防重入：同一套连招在播放期间忽略新的触发（按住触发键不会疯狂排队）。
//   - 总开关关闭、或目标进程不在前台时不发送。
//   - 播放放在独立 goroutine，避免卡住「按住连发」的 2ms 发送节拍。
func (e *Engine) startCombo(snap *snapshot, i int) {
	plan := snap.plans[i]
	if plan == nil || len(plan.steps) == 0 {
		return
	}
	if !plan.busy.CompareAndSwap(false, true) {
		return
	}
	label := entryLabel(snap.entries[i])
	if !e.masterOn.Load() {
		plan.busy.Store(false)
		return
	}
	if !e.foregroundMatches() {
		plan.busy.Store(false)
		e.logf("info", "一键连招未发送：目标进程不在前台（%s）", label)
		return
	}

	steps := plan.steps
	state := snap.states[i]
	go func() {
		defer plan.busy.Store(false)
		started := time.Now()
		for n, s := range steps {
			if err := sendKey(s.vk, false); err != nil {
				e.logf("warn", "连招发送失败：%v", err)
				return
			}
			time.Sleep(time.Duration(s.holdMs) * time.Millisecond)
			if err := sendKey(s.vk, true); err != nil {
				e.logf("warn", "连招发送失败：%v", err)
				return
			}
			if n < len(steps)-1 && s.gapMs > 0 {
				time.Sleep(time.Duration(s.gapMs) * time.Millisecond)
			}
		}
		state.taps.Add(1)
		e.logf("info", "一键连招：%s（%d 步，用时 %dms）", label, len(steps), time.Since(started).Milliseconds())
	}()
}

// logThrottled 记录日志，但同一按键 3 秒内最多一条（「按住连发」按下很频繁）。
func (e *Engine) logThrottled(st *entryState, format string, args ...any) {
	now := time.Now().UnixMilli()
	if now-st.lastLogAt.Load() < 3000 {
		return
	}
	st.lastLogAt.Store(now)
	e.logf("info", format, args...)
}

func (e *Engine) startListener() error {
	hookOwner = e
	ready := make(chan error, 1)
	tidCh := make(chan uint32, 1)

	go func() {
		runtime.LockOSThread()
		defer runtime.UnlockOSThread()

		hMod, _, _ := procGetModuleHandle.Call(0)
		h, _, callErr := procSetWindowsHookEx.Call(whKeyboardLL, hookProc, hMod, 0)
		if h == 0 {
			ready <- fmt.Errorf("安装键盘钩子失败：%v", callErr)
			return
		}
		e.mu.Lock()
		e.hook = h
		e.mu.Unlock()

		// 先建立线程消息队列，PostThreadMessage(WM_QUIT) 才能投递进来。
		var m msgT
		procPeekMessage.Call(uintptr(unsafe.Pointer(&m)), 0, 0, 0, pmRemove)
		tid := windows.GetCurrentThreadId()
		tidCh <- tid
		e.registerMasterHotkey()
		defer procUnregisterHotKey.Call(0, hotkeyIDMaster)
		ready <- nil

		for {
			r, _, _ := procGetMessage.Call(uintptr(unsafe.Pointer(&m)), 0, 0, 0)
			if int32(r) <= 0 {
				break
			}
			switch m.message {
			case wmHotkey:
				if m.wParam == hotkeyIDMaster {
					e.setMaster(!e.masterOn.Load(), true)
				}
			case wmAppReloadHotkey:
				e.registerMasterHotkey()
			}
		}
		procUnhookWindowsHookEx.Call(h)
		e.mu.Lock()
		e.hook = 0
		e.mu.Unlock()
	}()

	if err := <-ready; err != nil {
		return err
	}
	tid := <-tidCh
	e.mu.Lock()
	e.msgTID = tid
	e.mu.Unlock()
	return nil
}

// ---------- 内部：发送循环 ----------

func (e *Engine) loop(stopCh, doneCh chan struct{}) {
	defer close(doneCh)
	ticker := time.NewTicker(tickInterval)
	defer ticker.Stop()
	nextScan := time.Now()

	for {
		select {
		case <-stopCh:
			return
		case <-ticker.C:
		}
		e.tick(&nextScan)
	}
}

func (e *Engine) tick(nextScan *time.Time) {
	snap := e.snap.Load()
	if snap == nil {
		return
	}
	now := time.Now()

	// 松开确认
	for _, st := range snap.states {
		if ra := st.releaseAt.Load(); ra != 0 && now.UnixNano() > ra {
			st.releaseAt.Store(0)
			st.held.Store(false)
		}
	}

	// 前台门控
	if now.After(*nextScan) {
		*nextScan = now.Add(targetScanInterval)
		e.refreshTargets(snap)
	}
	fg := e.foregroundMatches()
	e.foreground.Store(fg)

	// 总开关关闭时不发送（但监听保持，热键才能再打开）
	if !e.masterOn.Load() {
		return
	}

	for i, en := range snap.entries {
		if !en.Enabled || en.Type == TypeCombo {
			continue // 连招由触发键驱动，不参与常驻发送循环
		}
		st := snap.states[i]
		if !st.held.Load() {
			continue
		}
		if !fg {
			continue
		}
		if last := st.lastTap.Load(); last != 0 && now.UnixNano()-last < int64(en.IntervalMs)*int64(time.Millisecond) {
			continue
		}
		st.lastTap.Store(now.UnixNano())
		if err := tapKey(snap.vks[i], en.HoldMs); err != nil {
			e.logf("warn", "连发发送失败：%v", err)
			continue
		}
		st.taps.Add(1)
	}
}

func (e *Engine) refreshTargets(snap *snapshot) {
	cfg := e.Config()
	out := map[uint32]bool{}
	for _, name := range cfg.Targets {
		for pid := range pidsByExe(name) {
			out[pid] = true
		}
	}
	e.mu.Lock()
	e.targetPids = out
	e.mu.Unlock()
}

func (e *Engine) foregroundMatches() bool {
	e.mu.Lock()
	pids := e.targetPids
	e.mu.Unlock()
	hwnd, _, _ := procGetForeground.Call()
	if hwnd == 0 {
		return false
	}
	var pid uint32
	procGetWindowPid.Call(hwnd, uintptr(unsafe.Pointer(&pid)))
	return pids[pid]
}

// ---------- 内部：发送 ----------

func scanOf(vk uint16) uint16 {
	r, _, _ := procMapVirtualKey.Call(uintptr(vk), 0 /* MAPVK_VK_TO_VSC */)
	return uint16(r & 0xFF)
}

func sendKey(vk uint16, up bool) error {
	flags := uint32(keyeventfScancode)
	if up {
		flags |= keyeventfKeyup
	}
	in := input{typ: inputKeyboard}
	in.ki.wScan = scanOf(vk)
	in.ki.dwFlags = flags
	if r, _, err := procSendInput.Call(1, uintptr(unsafe.Pointer(&in)), unsafe.Sizeof(in)); r != 1 {
		return fmt.Errorf("SendInput 返回 %d（%v），通常是没有以管理员身份运行", r, err)
	}
	return nil
}

func tapKey(vk uint16, holdMs int) error {
	if err := sendKey(vk, false); err != nil {
		return err
	}
	time.Sleep(time.Duration(holdMs) * time.Millisecond)
	return sendKey(vk, true)
}

// pidsByExe 用工具快照按进程名列出 PID（不打开进程句柄，因此对高完整性进程同样有效）。
func pidsByExe(name string) map[uint32]bool {
	out := map[uint32]bool{}
	snap, _, _ := procCreateSnapshot.Call(th32csSnapProcess, 0)
	if snap == 0 || snap == ^uintptr(0) {
		return out
	}
	defer procCloseHandle.Call(snap)
	var e processEntry32
	e.dwSize = uint32(unsafe.Sizeof(e))
	r, _, _ := procProcess32First.Call(snap, uintptr(unsafe.Pointer(&e)))
	for r != 0 {
		if strings.EqualFold(windows.UTF16ToString(e.szExeFile[:]), name) {
			out[e.th32ProcessID] = true
		}
		e.dwSize = uint32(unsafe.Sizeof(e))
		r, _, _ = procProcess32Next.Call(snap, uintptr(unsafe.Pointer(&e)))
	}
	return out
}
