//go:build windows

// Package gui implements the small, dependency-free Win32 main window for the
// local DNF launcher. It uses only Go's standard library and user32/gdi32 via
// syscall; there is no animation and no external UI framework.
package gui

import (
	"fmt"
	"os"
	"runtime"
	"strings"
	"syscall"
	"unsafe"
)

const (
	windowTitle = "DNF 本地登录器 v3"
	windowClass = "DNFLauncherV2Wnd"

	clientWidth  = 960
	clientHeight = 600
	leftPanelW   = 552

	wmDestroy        = 0x0002
	wmSize           = 0x0005
	wmClose          = 0x0010
	wmSetFont        = 0x0030
	wmCommand        = 0x0111
	wmPaint          = 0x000F
	wmEraseBkgnd     = 0x0014
	wmCtlColorEdit   = 0x0133
	wmCtlColorBtn    = 0x0134
	wmCtlColorStatic = 0x0138

	wmAppUpdate     = 0x8000 + 1
	wmAppCloseReady = 0x8000 + 2

	wsChild       = 0x40000000
	wsVisible     = 0x10000000
	wsTabStop     = 0x00010000
	wsBorder      = 0x00800000
	wsVScroll     = 0x00200000
	wsCaption     = 0x00C00000
	wsSysMenu     = 0x00080000
	wsMinimize    = 0x00020000
	wsClipChild   = 0x02000000
	wsExAppWindow = 0x00040000
	wsGroup       = 0x00010000

	esAutoHScroll = 0x0080
	esPassword    = 0x0020
	esMultiline   = 0x0004
	esAutoVScroll = 0x0040
	esReadOnly    = 0x0800

	bsPushButton      = 0x0000
	bsDefPushButton   = 0x0001
	bsAutoCheckBox    = 0x0003
	bsAutoRadioButton = 0x0009

	ssLeft     = 0x0000
	ssNoPrefix = 0x0080

	bmGetCheck = 0x00F0
	bmSetCheck = 0x00F1
	bmClick    = 0x00F5
	bstChecked = 1
	bstUncheck = 0

	swShow    = 5
	swRestore = 9

	transparentBk = 1
)

// Control IDs. They are stable so a test harness can also find controls by
// ID if needed.
const (
	idTitleLeft    = 101
	idServerStatus = 102
	idServerInfo   = 103
	idFooter       = 104

	idBtnStartServer = 201
	idBtnStopServer  = 202

	idRenderTitle = 204
	idRenderD3D11 = 205
	idRenderD3D9  = 206
	idRenderHint  = 207

	idBtnDiagnostics = 208
	idBtnOpenLog     = 209

	idLoginTitle   = 301
	idAccountLabel = 302
	idAccountEdit  = 303
	idPassLabel    = 304
	idPassEdit     = 305
	idRemember     = 306
	idBtnEnter     = 307
	idFlowStatus   = 308
	idLogLabel     = 309
	idLog          = 310
)

// Level is the semantic colour of a status line.
type Level int

const (
	LevelNeutral Level = iota
	LevelOK
	LevelWarn
	LevelError
)

// Initial carries the static texts and initial state shown when the window
// first appears.
type Initial struct {
	Account      string
	Remember     bool
	RenderMode   string
	ServerInfo   string
	ServerStatus string
	ServerLevel  Level
	FlowStatus   string
	FlowLevel    Level
	LogLines     []string
	StartEnabled bool
	StopEnabled  bool
	EnterEnabled bool
}

// Handlers are invoked on the UI thread. Long work must be launched in a
// goroutine by the handler; UI updates from that goroutine go through UI.Post
// or the Set* methods, never by touching Win32 controls directly.
type Handlers struct {
	OnStartServer       func(u *UI)
	OnStopServer        func(u *UI)
	OnEnterGame         func(u *UI, account, password string, remember bool, renderMode string)
	OnExportDiagnostics func(u *UI)
	OnOpenLog           func(u *UI)
	OnClose             func(u *UI)
}

// StatusSymbol returns the status-line prefix for a semantic level.
func StatusSymbol(level Level) string {
	switch level {
	case LevelOK:
		return "● "
	case LevelWarn:
		return "◐ "
	case LevelError:
		return "✕ "
	default:
		return "○ "
	}
}

// Decorate prefixes text with its level symbol unless it already begins with
// one of the four status symbols. Empty text stays empty.
func Decorate(text string, level Level) string {
	if text == "" {
		return ""
	}
	for _, sym := range []string{"●", "◐", "✕", "○"} {
		if strings.HasPrefix(text, sym) {
			return text
		}
	}
	return StatusSymbol(level) + text
}

type UI struct {
	hwnd     uintptr
	handlers Handlers

	hAccount  uintptr
	hPassword uintptr
	hRemember uintptr
	hRender11 uintptr
	hRender9  uintptr
	hStart    uintptr
	hStop     uintptr
	hEnter    uintptr
	hDiag     uintptr
	hOpenLog  uintptr
	hSrvStat  uintptr
	hFlowStat uintptr
	hLog      uintptr

	fontTitle   uintptr
	fontSection uintptr
	fontLabel   uintptr
	fontButton  uintptr
	fontBigBtn  uintptr
	fontStatus  uintptr
	fontSmall   uintptr
	fontLog     uintptr

	brushDark    uintptr
	brushLight   uintptr
	brushLog     uintptr
	brushWhite   uintptr
	brushAccent  uintptr
	brushDivider uintptr

	queue chan func()

	serverLevel Level
	flowLevel   Level
	closing     bool
}

var (
	user32   = syscall.NewLazyDLL("user32.dll")
	gdi32    = syscall.NewLazyDLL("gdi32.dll")
	kernel32 = syscall.NewLazyDLL("kernel32.dll")

	procRegisterClassExW     = user32.NewProc("RegisterClassExW")
	procCreateWindowExW      = user32.NewProc("CreateWindowExW")
	procShowWindow           = user32.NewProc("ShowWindow")
	procUpdateWindow         = user32.NewProc("UpdateWindow")
	procGetMessageW          = user32.NewProc("GetMessageW")
	procTranslateMessage     = user32.NewProc("TranslateMessage")
	procDispatchMessageW     = user32.NewProc("DispatchMessageW")
	procDefWindowProcW       = user32.NewProc("DefWindowProcW")
	procPostQuitMessage      = user32.NewProc("PostQuitMessage")
	procDestroyWindow        = user32.NewProc("DestroyWindow")
	procPostMessageW         = user32.NewProc("PostMessageW")
	procSendMessageW         = user32.NewProc("SendMessageW")
	procSetWindowTextW       = user32.NewProc("SetWindowTextW")
	procGetWindowTextW       = user32.NewProc("GetWindowTextW")
	procGetWindowTextLengthW = user32.NewProc("GetWindowTextLengthW")
	procEnableWindow         = user32.NewProc("EnableWindow")
	procGetDlgCtrlID         = user32.NewProc("GetDlgCtrlID")
	procLoadCursorW          = user32.NewProc("LoadCursorW")
	procSetProcessDPIAware   = user32.NewProc("SetProcessDPIAware")
	procAdjustWindowRectEx   = user32.NewProc("AdjustWindowRectEx")
	procGetSystemMetrics     = user32.NewProc("GetSystemMetrics")
	procGetClientRect        = user32.NewProc("GetClientRect")
	procInvalidateRect       = user32.NewProc("InvalidateRect")
	procBeginPaint           = user32.NewProc("BeginPaint")
	procEndPaint             = user32.NewProc("EndPaint")
	procFillRect             = user32.NewProc("FillRect")
	procMessageBoxW          = user32.NewProc("MessageBoxW")

	procCreateSolidBrush = gdi32.NewProc("CreateSolidBrush")
	procCreateFontW      = gdi32.NewProc("CreateFontW")
	procSetTextColor     = gdi32.NewProc("SetTextColor")
	procSetBkColor       = gdi32.NewProc("SetBkColor")
	procSetBkMode        = gdi32.NewProc("SetBkMode")

	procGetModuleHandleW = kernel32.NewProc("GetModuleHandleW")
)

type point struct {
	x, y int32
}

type rect struct {
	left, top, right, bottom int32
}

type msg struct {
	hwnd    uintptr
	message uint32
	wParam  uintptr
	lParam  uintptr
	time    uint32
	pt      point
	private uint32
}

type paintStruct struct {
	hdc        uintptr
	fErase     int32
	rcPaint    rect
	fRestore   int32
	fIncUpdate int32
	reserved   [32]byte
}

type wndClassExW struct {
	size       uint32
	style      uint32
	wndProc    uintptr
	clsExtra   int32
	wndExtra   int32
	instance   uintptr
	icon       uintptr
	cursor     uintptr
	background uintptr
	menuName   *uint16
	className  *uint16
	iconSmall  uintptr
}

var (
	activeUI      *UI
	wndProcHandle uintptr
)

func rgb(r, g, b uint32) uintptr {
	return uintptr(r | (g << 8) | (b << 16))
}

func utf16ptr(s string) *uint16 {
	p, err := syscall.UTF16PtrFromString(s)
	if err != nil {
		p, _ = syscall.UTF16PtrFromString("")
	}
	return p
}

func getWindowText(h uintptr) string {
	n, _, _ := procGetWindowTextLengthW.Call(h)
	if n == 0 {
		return ""
	}
	buf := make([]uint16, n+2)
	procGetWindowTextW.Call(h, uintptr(unsafe.Pointer(&buf[0])), uintptr(len(buf)))
	return syscall.UTF16ToString(buf)
}

func setWindowText(h uintptr, text string) {
	p := utf16ptr(text)
	procSetWindowTextW.Call(h, uintptr(unsafe.Pointer(p)))
	runtime.KeepAlive(p)
}

// Run creates the main window, runs the Win32 message loop on a locked OS
// thread, and returns the process exit code (0 on a normal close).
func Run(initial Initial, handlers Handlers) int {
	runtime.LockOSThread()
	defer runtime.UnlockOSThread()

	procSetProcessDPIAware.Call()

	u := &UI{handlers: handlers, queue: make(chan func(), 256)}
	u.serverLevel = initial.ServerLevel
	u.flowLevel = initial.FlowLevel

	u.brushDark, _, _ = procCreateSolidBrush.Call(rgb(22, 26, 36))
	u.brushLight, _, _ = procCreateSolidBrush.Call(rgb(245, 246, 249))
	u.brushLog, _, _ = procCreateSolidBrush.Call(rgb(15, 18, 26))
	u.brushWhite, _, _ = procCreateSolidBrush.Call(rgb(255, 255, 255))
	u.brushAccent, _, _ = procCreateSolidBrush.Call(rgb(74, 144, 255))
	u.brushDivider, _, _ = procCreateSolidBrush.Call(rgb(214, 219, 228))

	u.fontTitle = createFont(30, 600, "Microsoft YaHei UI")
	u.fontSection = createFont(22, 600, "Microsoft YaHei UI")
	u.fontLabel = createFont(15, 400, "Microsoft YaHei UI")
	u.fontButton = createFont(15, 500, "Microsoft YaHei UI")
	u.fontBigBtn = createFont(19, 600, "Microsoft YaHei UI")
	u.fontStatus = createFont(16, 500, "Microsoft YaHei UI")
	u.fontSmall = createFont(13, 400, "Microsoft YaHei UI")
	u.fontLog = createFont(13, 400, "Consolas")

	hInst, _, _ := procGetModuleHandleW.Call(0)
	cursor, _, _ := procLoadCursorW.Call(0, 32512) // IDC_ARROW

	className := utf16ptr(windowClass)
	activeUI = u
	wndProcHandle = syscall.NewCallback(wndProc)
	wc := wndClassExW{
		size:       uint32(unsafe.Sizeof(wndClassExW{})),
		style:      0x0003, // CS_HREDRAW|CS_VREDRAW
		wndProc:    wndProcHandle,
		instance:   hInst,
		cursor:     cursor,
		background: 0,
		className:  className,
	}
	atom, _, _ := procRegisterClassExW.Call(uintptr(unsafe.Pointer(&wc)))
	runtime.KeepAlive(className)
	if atom == 0 {
		fmt.Fprintln(os.Stderr, "gui: RegisterClassExW failed")
		return 1
	}

	style := uint32(wsCaption | wsSysMenu | wsMinimize | wsClipChild)
	exStyle := uint32(wsExAppWindow)
	rc := rect{0, 0, clientWidth, clientHeight}
	procAdjustWindowRectEx.Call(uintptr(unsafe.Pointer(&rc)), uintptr(style), 0, uintptr(exStyle))
	w := rc.right - rc.left
	h := rc.bottom - rc.top
	screenW, _, _ := procGetSystemMetrics.Call(0)
	screenH, _, _ := procGetSystemMetrics.Call(1)
	x := (int32(screenW) - w) / 2
	y := (int32(screenH) - h) / 2
	if x < 0 {
		x = 0
	}
	if y < 0 {
		y = 0
	}

	titlePtr := utf16ptr(windowTitle)
	hwnd, _, _ := procCreateWindowExW.Call(
		uintptr(exStyle),
		uintptr(unsafe.Pointer(className)),
		uintptr(unsafe.Pointer(titlePtr)),
		uintptr(style),
		uintptr(x), uintptr(y), uintptr(w), uintptr(h),
		0, 0, hInst, 0,
	)
	runtime.KeepAlive(className)
	runtime.KeepAlive(titlePtr)
	if hwnd == 0 {
		fmt.Fprintln(os.Stderr, "gui: CreateWindowExW failed")
		return 2
	}
	u.hwnd = hwnd
	u.createControls(initial)
	procShowWindow.Call(u.hwnd, swShow)
	procUpdateWindow.Call(u.hwnd)

	var m msg
	for {
		r, _, _ := procGetMessageW.Call(uintptr(unsafe.Pointer(&m)), 0, 0, 0)
		if int32(r) <= 0 {
			break
		}
		procTranslateMessage.Call(uintptr(unsafe.Pointer(&m)))
		procDispatchMessageW.Call(uintptr(unsafe.Pointer(&m)))
	}
	return 0
}

func createFont(height int32, weight int32, face string) uintptr {
	p := utf16ptr(face)
	h, _, _ := procCreateFontW.Call(
		uintptr(height), 0, 0, 0,
		uintptr(weight),
		0, 0, 0,
		1, // DEFAULT_CHARSET
		0, 0,
		5, // CLEARTYPE_QUALITY
		0,
		uintptr(unsafe.Pointer(p)),
	)
	runtime.KeepAlive(p)
	return h
}

func (u *UI) addControl(class, text string, style uint32, exStyle uint32, x, y, w, h int32, id int, font uintptr) uintptr {
	cls := utf16ptr(class)
	txt := utf16ptr(text)
	hwnd, _, _ := procCreateWindowExW.Call(
		uintptr(exStyle),
		uintptr(unsafe.Pointer(cls)),
		uintptr(unsafe.Pointer(txt)),
		uintptr(style),
		uintptr(x), uintptr(y), uintptr(w), uintptr(h),
		u.hwnd, uintptr(id), 0, 0,
	)
	runtime.KeepAlive(cls)
	runtime.KeepAlive(txt)
	if hwnd != 0 && font != 0 {
		procSendMessageW.Call(hwnd, wmSetFont, font, 1)
	}
	return hwnd
}

func (u *UI) createControls(initial Initial) {
	const (
		staticStyle = wsChild | wsVisible | ssLeft | ssNoPrefix
		buttonStyle = wsChild | wsVisible | wsTabStop | bsPushButton
		editStyle   = wsChild | wsVisible | wsBorder | wsTabStop | esAutoHScroll
	)

	// Left panel: server status + controls.
	u.addControl("STATIC", "服务端", staticStyle, 0, 36, 38, 300, 40, idTitleLeft, u.fontTitle)
	u.hSrvStat = u.addControl("STATIC", Decorate(initial.ServerStatus, initial.ServerLevel), staticStyle, 0, 36, 100, 482, 66, idServerStatus, u.fontStatus)
	u.hStart = u.addControl("BUTTON", "启动服务端", buttonStyle, 0, 36, 184, 204, 44, idBtnStartServer, u.fontButton)
	u.hStop = u.addControl("BUTTON", "停止服务端", buttonStyle, 0, 260, 184, 204, 44, idBtnStopServer, u.fontButton)
	u.addControl("STATIC", initial.ServerInfo, staticStyle, 0, 36, 254, 482, 84, idServerInfo, u.fontSmall)

	// Left panel render selector card: DX11 default, DX9 kept for comparison.
	u.addControl("STATIC", "画面渲染（传给 DNF 客户端）", staticStyle, 0, 52, 368, 360, 24, idRenderTitle, u.fontLabel)
	u.hRender11 = u.addControl("BUTTON", "DirectX 11（默认）", wsChild|wsVisible|wsTabStop|wsGroup|bsAutoRadioButton, 0, 52, 396, 210, 24, idRenderD3D11, u.fontLabel)
	u.hRender9 = u.addControl("BUTTON", "DirectX 9（对照）", wsChild|wsVisible|wsTabStop|bsAutoRadioButton, 0, 268, 396, 200, 24, idRenderD3D9, u.fontLabel)
	u.addControl("STATIC", "DirectX 11 使用 --d3d11=1；DirectX 9 使用 --d3d9=1", staticStyle, 0, 52, 428, 450, 22, idRenderHint, u.fontSmall)
	u.hDiag = u.addControl("BUTTON", "导出诊断包", buttonStyle, 0, 36, 484, 234, 36, idBtnDiagnostics, u.fontButton)
	u.hOpenLog = u.addControl("BUTTON", "打开日志文件", buttonStyle, 0, 284, 484, 234, 36, idBtnOpenLog, u.fontButton)
	u.addControl("STATIC", "本地单机模式 · 登录器 v3", staticStyle, 0, 36, 552, 480, 24, idFooter, u.fontSmall)

	// Right panel: login form + log box.
	u.addControl("STATIC", "账号登录", staticStyle, 0, 588, 40, 300, 34, idLoginTitle, u.fontSection)
	u.addControl("STATIC", "账号", staticStyle, 0, 588, 94, 300, 22, idAccountLabel, u.fontLabel)
	u.hAccount = u.addControl("EDIT", initial.Account, editStyle, 0, 588, 118, 332, 34, idAccountEdit, u.fontLabel)
	u.addControl("STATIC", "密码（可留空）", staticStyle, 0, 588, 168, 300, 22, idPassLabel, u.fontLabel)
	u.hPassword = u.addControl("EDIT", "", wsChild|wsVisible|wsBorder|wsTabStop|esAutoHScroll|esPassword, 0, 588, 192, 332, 34, idPassEdit, u.fontLabel)
	u.hRemember = u.addControl("BUTTON", "记住账号", wsChild|wsVisible|wsTabStop|bsAutoCheckBox, 0, 588, 240, 180, 24, idRemember, u.fontLabel)
	u.hEnter = u.addControl("BUTTON", "进入游戏", wsChild|wsVisible|wsTabStop|bsDefPushButton, 0, 588, 280, 332, 50, idBtnEnter, u.fontBigBtn)
	u.hFlowStat = u.addControl("STATIC", Decorate(initial.FlowStatus, initial.FlowLevel), staticStyle, 0, 588, 344, 340, 46, idFlowStatus, u.fontLabel)
	u.addControl("STATIC", "最近日志", staticStyle, 0, 588, 398, 300, 20, idLogLabel, u.fontSmall)
	logStyle := uint32(wsChild | wsVisible | wsBorder | wsVScroll | esMultiline | esAutoVScroll | esReadOnly)
	u.hLog = u.addControl("EDIT", formatLogLines(initial.LogLines), logStyle, 0, 588, 422, 332, 152, idLog, u.fontLog)

	if initial.Remember {
		procSendMessageW.Call(u.hRemember, bmSetCheck, bstChecked, 0)
	}
	if initial.RenderMode == "d3d9" {
		procSendMessageW.Call(u.hRender9, bmSetCheck, bstChecked, 0)
	} else {
		procSendMessageW.Call(u.hRender11, bmSetCheck, bstChecked, 0)
	}
	u.enable(u.hStart, initial.StartEnabled)
	u.enable(u.hStop, initial.StopEnabled)
	u.enable(u.hEnter, initial.EnterEnabled)
}

func formatLogLines(lines []string) string {
	if len(lines) == 0 {
		return "（暂无日志）"
	}
	out := ""
	for i, line := range lines {
		if i > 0 {
			out += "\r\n"
		}
		out += line
	}
	return out
}

func (u *UI) enable(h uintptr, on bool) {
	if h == 0 {
		return
	}
	if on {
		procEnableWindow.Call(h, 1)
	} else {
		procEnableWindow.Call(h, 0)
	}
}

// Post schedules fn to run on the UI thread. It is safe to call from worker
// goroutines. If the UI is already gone, fn is dropped.
func (u *UI) Post(fn func()) {
	if u == nil || fn == nil {
		return
	}
	select {
	case u.queue <- fn:
		procPostMessageW.Call(u.hwnd, wmAppUpdate, 0, 0)
	default:
		// Queue full: drop rather than block a worker (status updates coalesce).
	}
}

// SetServerStatus is safe to call from any goroutine.
func (u *UI) SetServerStatus(text string, level Level) {
	u.Post(func() { u.SetServerStatusNow(text, level) })
}

func (u *UI) SetFlowStatus(text string, level Level) {
	u.Post(func() { u.SetFlowStatusNow(text, level) })
}

func (u *UI) SetLogLines(lines []string) {
	copyLines := append([]string(nil), lines...)
	u.Post(func() { u.SetLogLinesNow(copyLines) })
}

func (u *UI) SetButtons(startEnabled, stopEnabled, enterEnabled bool) {
	u.Post(func() { u.SetButtonsNow(startEnabled, stopEnabled, enterEnabled) })
}

// The *Now methods must only be called on the UI thread (from a handler or
// from a closure queued with Post).
func (u *UI) SetServerStatusNow(text string, level Level) {
	u.serverLevel = level
	setWindowText(u.hSrvStat, Decorate(text, level))
	procInvalidateRect.Call(u.hSrvStat, 0, 1)
}

func (u *UI) SetFlowStatusNow(text string, level Level) {
	u.flowLevel = level
	setWindowText(u.hFlowStat, Decorate(text, level))
	procInvalidateRect.Call(u.hFlowStat, 0, 1)
}

func (u *UI) SetLogLinesNow(lines []string) {
	setWindowText(u.hLog, formatLogLines(lines))
}

func (u *UI) SetButtonsNow(startEnabled, stopEnabled, enterEnabled bool) {
	u.enable(u.hStart, startEnabled)
	u.enable(u.hStop, stopEnabled)
	u.enable(u.hEnter, enterEnabled)
}

func (u *UI) SetClosing(text string) {
	u.Post(func() {
		u.closing = true
		u.enable(u.hStart, false)
		u.enable(u.hStop, false)
		u.enable(u.hEnter, false)
		u.enable(u.hDiag, false)
		u.enable(u.hOpenLog, false)
		u.flowLevel = LevelWarn
		setWindowText(u.hFlowStat, Decorate(text, LevelWarn))
		procInvalidateRect.Call(u.hFlowStat, 0, 1)
	})
}

// CloseNow asks the message loop to destroy the window. The caller must have
// finished stopping child processes first.
func (u *UI) CloseNow() {
	if u == nil {
		return
	}
	procPostMessageW.Call(u.hwnd, wmAppCloseReady, 0, 0)
}

func (u *UI) readInputs() (account, password string, remember bool) {
	account = getWindowText(u.hAccount)
	password = getWindowText(u.hPassword)
	r, _, _ := procSendMessageW.Call(u.hRemember, bmGetCheck, 0, 0)
	return account, password, r == bstChecked
}

func (u *UI) selectedRenderMode() string {
	r, _, _ := procSendMessageW.Call(u.hRender9, bmGetCheck, 0, 0)
	if r == bstChecked {
		return "d3d9"
	}
	return "d3d11"
}

// AskErrorMessageBox shows a modal error dialog; used only for failure paths.
func AskErrorMessageBox(title, text string, dialogEnabled bool) {
	tp := utf16ptr(title)
	xp := utf16ptr(text)
	if dialogEnabled {
		procMessageBoxW.Call(0, uintptr(unsafe.Pointer(xp)), uintptr(unsafe.Pointer(tp)), 0x10) // MB_ICONERROR
	}
	runtime.KeepAlive(tp)
	runtime.KeepAlive(xp)
}

func controlID(h uintptr) int {
	id, _, _ := procGetDlgCtrlID.Call(h)
	return int(int32(id))
}

func wndProc(hwnd uintptr, message uint32, wParam, lParam uintptr) uintptr {
	u := activeUI
	if u == nil {
		r, _, _ := procDefWindowProcW.Call(hwnd, uintptr(message), wParam, lParam)
		return r
	}
	switch message {
	case wmClose:
		if u.closing {
			return 0
		}
		u.closing = true
		u.enable(u.hStart, false)
		u.enable(u.hStop, false)
		u.enable(u.hEnter, false)
		u.enable(u.hDiag, false)
		u.enable(u.hOpenLog, false)
		u.flowLevel = LevelWarn
		setWindowText(u.hFlowStat, Decorate("正在关闭并清理本登录器启动的进程…", LevelWarn))
		procInvalidateRect.Call(u.hFlowStat, 0, 1)
		if u.handlers.OnClose != nil {
			// OnClose is expected to stop child processes asynchronously and
			// call u.CloseNow() when cleanup has completed.
			u.handlers.OnClose(u)
		} else {
			procDestroyWindow.Call(hwnd)
		}
		return 0
	case wmAppUpdate:
		for {
			select {
			case fn := <-u.queue:
				fn()
			default:
				return 0
			}
		}
	case wmAppCloseReady:
		procDestroyWindow.Call(hwnd)
		return 0
	case wmCommand:
		id := int(uint32(wParam) & 0xFFFF)
		code := int((wParam >> 16) & 0xFFFF)
		if code == 0 { // BN_CLICKED for buttons/checkbox
			switch id {
			case idBtnStartServer:
				if u.handlers.OnStartServer != nil {
					u.handlers.OnStartServer(u)
				}
			case idBtnStopServer:
				if u.handlers.OnStopServer != nil {
					u.handlers.OnStopServer(u)
				}
			case idBtnEnter:
				if u.handlers.OnEnterGame != nil {
					account, password, remember := u.readInputs()
					u.handlers.OnEnterGame(u, account, password, remember, u.selectedRenderMode())
				}
			case idBtnDiagnostics:
				if u.handlers.OnExportDiagnostics != nil {
					u.handlers.OnExportDiagnostics(u)
				}
			case idBtnOpenLog:
				if u.handlers.OnOpenLog != nil {
					u.handlers.OnOpenLog(u)
				}
			}
		}
		return 0
	case wmCtlColorStatic:
		hdc := wParam
		id := controlID(lParam)
		procSetBkMode.Call(hdc, transparentBk)
		switch id {
		case idTitleLeft:
			procSetTextColor.Call(hdc, rgb(245, 247, 251))
			return u.brushDark
		case idServerStatus:
			switch u.serverLevel {
			case LevelOK:
				procSetTextColor.Call(hdc, rgb(126, 231, 166))
			case LevelWarn:
				procSetTextColor.Call(hdc, rgb(255, 210, 122))
			case LevelError:
				procSetTextColor.Call(hdc, rgb(255, 135, 135))
			default:
				procSetTextColor.Call(hdc, rgb(224, 230, 242))
			}
			return u.brushDark
		case idServerInfo, idFooter:
			procSetTextColor.Call(hdc, rgb(150, 160, 180))
			return u.brushDark
		case idRenderTitle:
			procSetTextColor.Call(hdc, rgb(22, 26, 36))
			return u.brushWhite
		case idRenderHint:
			procSetTextColor.Call(hdc, rgb(96, 104, 120))
			return u.brushWhite
		case idLoginTitle:
			procSetTextColor.Call(hdc, rgb(22, 26, 36))
			return u.brushLight
		case idAccountLabel, idPassLabel, idLogLabel:
			procSetTextColor.Call(hdc, rgb(72, 80, 96))
			return u.brushLight
		case idFlowStatus:
			switch u.flowLevel {
			case LevelOK:
				procSetTextColor.Call(hdc, rgb(18, 132, 86))
			case LevelWarn:
				procSetTextColor.Call(hdc, rgb(176, 112, 16))
			case LevelError:
				procSetTextColor.Call(hdc, rgb(196, 48, 48))
			default:
				procSetTextColor.Call(hdc, rgb(72, 80, 96))
			}
			return u.brushLight
		case idLog:
			procSetTextColor.Call(hdc, rgb(208, 216, 230))
			return u.brushLog
		default:
			procSetTextColor.Call(hdc, rgb(40, 44, 52))
			return u.brushLight
		}
	case wmCtlColorEdit:
		hdc := wParam
		id := controlID(lParam)
		if id == idLog {
			procSetBkMode.Call(hdc, transparentBk)
			procSetTextColor.Call(hdc, rgb(208, 216, 230))
			return u.brushLog
		}
		procSetTextColor.Call(hdc, rgb(24, 28, 36))
		return u.brushWhite
	case wmCtlColorBtn:
		hdc := wParam
		id := controlID(lParam)
		if id == idRemember {
			procSetTextColor.Call(hdc, rgb(40, 44, 52))
			return u.brushLight
		}
		if id == idRenderD3D11 || id == idRenderD3D9 {
			procSetBkMode.Call(hdc, transparentBk)
			procSetTextColor.Call(hdc, rgb(40, 44, 52))
			return u.brushWhite
		}
		r, _, _ := procDefWindowProcW.Call(hwnd, uintptr(message), wParam, lParam)
		return r
	case wmEraseBkgnd:
		return 1
	case wmPaint:
		var ps paintStruct
		hdc, _, _ := procBeginPaint.Call(hwnd, uintptr(unsafe.Pointer(&ps)))
		var client rect
		procGetClientRect.Call(hwnd, uintptr(unsafe.Pointer(&client)))
		procFillRect.Call(hdc, uintptr(unsafe.Pointer(&client)), u.brushLight)
		left := rect{0, 0, leftPanelW, client.bottom}
		procFillRect.Call(hdc, uintptr(unsafe.Pointer(&left)), u.brushDark)
		// White render-selector card inside the dark left panel.
		renderCard := rect{36, 356, 518, 470}
		procFillRect.Call(hdc, uintptr(unsafe.Pointer(&renderCard)), u.brushWhite)
		// Short accent bar under the left title.
		accent := rect{36, 86, 92, 89}
		procFillRect.Call(hdc, uintptr(unsafe.Pointer(&accent)), u.brushAccent)
		// Subtle divider between the two panels.
		divider := rect{leftPanelW, 0, leftPanelW + 1, client.bottom}
		procFillRect.Call(hdc, uintptr(unsafe.Pointer(&divider)), u.brushDivider)
		procEndPaint.Call(hwnd, uintptr(unsafe.Pointer(&ps)))
		return 0
	case wmDestroy:
		procPostQuitMessage.Call(0)
		return 0
	}
	r, _, _ := procDefWindowProcW.Call(hwnd, uintptr(message), wParam, lParam)
	return r
}
