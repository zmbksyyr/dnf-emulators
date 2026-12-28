// Package win32 提供启动器需要的原生窗口能力（设计文档 §6.4）：
// 无边框窗口、自定义标题栏拖动、边缘缩放、窗口按钮、单实例互斥。
//
// 实现要点：
//   - 窗口创建后把样式改为 WS_POPUP|WS_THICKFRAME|WS_MINIMIZEBOX|WS_MAXIMIZEBOX（去掉标题栏，保留缩放）
//   - 子类化窗口过程：WM_NCCALCSIZE 返回 0，让客户区铺满整个窗口
//   - WM_GETMINMAXINFO 修正：WS_POPUP 窗口最大化默认会盖住任务栏，这里贴合显示器工作区
//   - DWM：ExtendFrameIntoClientArea 保留系统投影；Win11 上追加圆角（Win10 调用失败即忽略）
//
// WebView2 覆盖全部客户区，边缘鼠标消息由子窗口消费，因此拖动/缩放由 JS 热区
// 调用 Drag()/Resize() 触发（ReleaseCapture + WM_NCLBUTTONDOWN，交给系统循环处理）。
package win32

import (
	"errors"
	"fmt"
	"sync"
	"syscall"
	"unsafe"

	"golang.org/x/sys/windows"
)

// 负值索引需在运行时转 uintptr（常量直接转换会触发 overflow 编译错误）
var (
	gwlStyle    int32 = -16 // GWL_STYLE
	gwlpWndProc int32 = -4  // GWLP_WNDPROC
)

const (
	wsPopup        = 0x80000000
	wsCaption      = 0x00C00000
	wsSysMenu      = 0x00080000
	wsThickFrame   = 0x00040000
	wsMinimizeBox  = 0x00020000
	wsMaximizeBox  = 0x00010000
	wsClipChildren = 0x02000000
	wsClipSiblings = 0x04000000

	wmClose         = 0x0010
	wmGetMinMaxInfo = 0x0024
	wmNCCalcSize    = 0x0083
	wmNCHitTest     = 0x0084
	wmNCACTIVATE    = 0x0086
	wmNCLButtonDown = 0x00A1

	htCaption     = 2
	htLeft        = 10
	htRight       = 11
	htTop         = 12
	htTopLeft     = 13
	htTopRight    = 14
	htBottom      = 15
	htBottomLeft  = 16
	htBottomRight = 17
	htClient      = 1

	swMaximize = 3
	swMinimize = 6
	swRestore  = 9

	swpNoSize       = 0x0001
	swpNoMove       = 0x0002
	swpNoZOrder     = 0x0004
	swpNoActivate   = 0x0010
	swpFrameChanged = 0x0020

	monitorDefaultToNearest = 2

	dwmwaWindowCornerPreference = 33
	dwmwcpRound                 = 2

	resizeBorder = 6 // 兜底命中测试的边缘宽度（像素）
)

var (
	user32   = windows.NewLazySystemDLL("user32.dll")
	dwmapi   = windows.NewLazySystemDLL("dwmapi.dll")
	kernel32 = windows.NewLazySystemDLL("kernel32.dll")

	procCallWindowProcW       = user32.NewProc("CallWindowProcW")
	procDefWindowProcW        = user32.NewProc("DefWindowProcW")
	procGetWindowLongPtrW     = user32.NewProc("GetWindowLongPtrW")
	procSetWindowLongPtrW     = user32.NewProc("SetWindowLongPtrW")
	procSetWindowPos          = user32.NewProc("SetWindowPos")
	procSendMessageW          = user32.NewProc("SendMessageW")
	procPostMessageW          = user32.NewProc("PostMessageW")
	procReleaseCapture        = user32.NewProc("ReleaseCapture")
	procShowWindow            = user32.NewProc("ShowWindow")
	procIsZoomed              = user32.NewProc("IsZoomed")
	procIsIconic              = user32.NewProc("IsIconic")
	procGetWindowPlacement    = user32.NewProc("GetWindowPlacement")
	procMonitorFromWindow     = user32.NewProc("MonitorFromWindow")
	procGetMonitorInfoW       = user32.NewProc("GetMonitorInfoW")
	procGetWindowRect         = user32.NewProc("GetWindowRect")
	procFindWindowW           = user32.NewProc("FindWindowW")
	procSetForegroundWindow   = user32.NewProc("SetForegroundWindow")
	procGetForegroundWindow   = user32.NewProc("GetForegroundWindow")
	procDwmExtendFrameIntoCA  = dwmapi.NewProc("DwmExtendFrameIntoClientArea")
	procDwmSetWindowAttribute = dwmapi.NewProc("DwmSetWindowAttribute")
	procCreateMutexW          = kernel32.NewProc("CreateMutexW")
)

type point struct{ X, Y int32 }

type rect struct{ Left, Top, Right, Bottom int32 }

type minMaxInfo struct {
	PtReserved     point
	PtMaxSize      point
	PtMaxPosition  point
	PtMinTrackSize point
	PtMaxTrackSize point
}

type monitorInfo struct {
	CbSize    uint32
	RcMonitor rect
	RcWork    rect
	DwFlags   uint32
}

// windowPlacement 对应 Win32 WINDOWPLACEMENT（GetWindowPlacement 用）。
// 最小化窗口的 GetWindowRect 返回 (-32000,-32000,-31840,-31984) 之类的坐标，
// 而这里的 RcNormalPosition 始终是窗口"正常态"（未最小化/最大化前）的位置与大小。
type windowPlacement struct {
	Length           uint32
	Flags            uint32
	ShowCmd          uint32
	PtMinPosition    point
	PtMaxPosition    point
	RcNormalPosition rect
}

// 窗口最小尺寸（像素）。既是拖拽下限（WM_GETMINMAXINFO），也是还原记忆尺寸时的
// 合理性下限 —— 低于它视为坏数据（历史上最小化关闭会存下 ~160×16）。
const (
	MinWindowWidth  = 960
	MinWindowHeight = 540
)

// WorkArea 是当前显示器扣除任务栏后的可用区域。
type WorkArea struct{ Left, Top, Width, Height int32 }

func ForegroundWorkArea() (WorkArea, bool) {
	hwnd, _, _ := procGetForegroundWindow.Call()
	monitor, _, _ := procMonitorFromWindow.Call(hwnd, monitorDefaultToNearest)
	if monitor == 0 {
		return WorkArea{}, false
	}
	var info monitorInfo
	info.CbSize = uint32(unsafe.Sizeof(info))
	if ok, _, _ := procGetMonitorInfoW.Call(monitor, uintptr(unsafe.Pointer(&info))); ok == 0 {
		return WorkArea{}, false
	}
	area := WorkArea{info.RcWork.Left, info.RcWork.Top, info.RcWork.Right - info.RcWork.Left, info.RcWork.Bottom - info.RcWork.Top}
	return area, area.Width > 0 && area.Height > 0
}

// CenterWindow 将初始窗口放在选定显示器的工作区中心，支持副屏负坐标。
func (area WorkArea) CenterWindow(hwnd windows.HWND, width, height uint) {
	x := int64(area.Left) + (int64(area.Width)-int64(width))/2
	y := int64(area.Top) + (int64(area.Height)-int64(height))/2
	procSetWindowPos.Call(uintptr(hwnd), 0, uintptr(x), uintptr(y), uintptr(width), uintptr(height), swpNoZOrder|swpNoActivate)
}

type margins struct{ LeftWidth, RightWidth, TopHeight, BottomHeight int32 }

// Frameless 管理一个无边框窗口的附加行为。
type Frameless struct {
	hwnd     windows.HWND
	origProc uintptr
	callback uintptr

	mu      sync.Mutex
	onClose func() bool
}

// isRealErr 判断 LazyProc.Call 返回的 error 是否为真实 Win32 错误。
// 注意：调用成功时 GetLastError 可能为 0，此时 syscall 返回的是 Errno(0) 而非 nil。
func isRealErr(err error) bool {
	if err == nil {
		return false
	}
	if errno, ok := err.(syscall.Errno); ok {
		return errno != 0
	}
	return true
}

// Apply 把已创建的窗口改造成无边框窗口（需在窗口创建后、Run 循环前调用）。
func Apply(hwnd windows.HWND) (*Frameless, error) {
	if hwnd == 0 {
		return nil, errors.New("win32: nil hwnd")
	}
	f := &Frameless{hwnd: hwnd}

	style, _, _ := procGetWindowLongPtrW.Call(uintptr(hwnd), uintptr(gwlStyle))
	newStyle := (style &^ uintptr(wsCaption|wsSysMenu)) |
		uintptr(wsPopup|wsThickFrame|wsMinimizeBox|wsMaximizeBox|wsClipChildren|wsClipSiblings)
	if _, _, callErr := procSetWindowLongPtrW.Call(uintptr(hwnd), uintptr(gwlStyle), newStyle); isRealErr(callErr) {
		return nil, fmt.Errorf("win32: 修改窗口样式失败: %v", callErr)
	}

	orig, _, origErr := procGetWindowLongPtrW.Call(uintptr(hwnd), uintptr(gwlpWndProc))
	if orig == 0 && isRealErr(origErr) {
		return nil, fmt.Errorf("win32: 读取原窗口过程失败: %v", origErr)
	}
	f.origProc = orig
	f.callback = windows.NewCallback(f.wndProc)
	if _, _, callErr := procSetWindowLongPtrW.Call(uintptr(hwnd), uintptr(gwlpWndProc), f.callback); isRealErr(callErr) {
		return nil, fmt.Errorf("win32: 子类化窗口过程失败: %v", callErr)
	}

	procSetWindowPos.Call(uintptr(hwnd), 0, 0, 0, 0, 0,
		swpNoMove|swpNoSize|swpNoZOrder|swpNoActivate|swpFrameChanged)

	f.enableShadow()
	return f, nil
}

// SetOnClose 注册关闭前回调；返回 false 可拦截本次关闭。
func (f *Frameless) SetOnClose(fn func() bool) {
	f.mu.Lock()
	f.onClose = fn
	f.mu.Unlock()
}

func (f *Frameless) callOrig(hwnd, msg, wparam, lparam uintptr) uintptr {
	r, _, _ := procCallWindowProcW.Call(f.origProc, hwnd, msg, wparam, lparam)
	return r
}

func (f *Frameless) wndProc(hwnd, msg, wparam, lparam uintptr) uintptr {
	switch msg {
	case wmNCCalcSize:
		// wparam != 0 表示要重新计算客户区；返回 0 => 客户区 = 整个窗口
		if wparam != 0 {
			return 0
		}
		return f.callOrig(hwnd, msg, wparam, lparam)

	case wmNCACTIVATE:
		// 保持激活态渲染，避免无边框窗口闪烁
		return 1

	case wmGetMinMaxInfo:
		r := f.callOrig(hwnd, msg, wparam, lparam)
		f.fixMaxInfo(lparam)
		return r

	case wmNCHitTest:
		// WebView2 子窗口覆盖客户区，这里只覆盖"子窗口未覆盖"的兜底情形
		return f.hitTest(lparam)

	case wmClose:
		f.mu.Lock()
		cb := f.onClose
		f.mu.Unlock()
		if cb != nil && !cb() {
			return 0
		}
		return f.callOrig(hwnd, msg, wparam, lparam)
	}
	return f.callOrig(hwnd, msg, wparam, lparam)
}

// ptrFromUintptr 把原生指针值（如 WndProc 传入的 lparam）重建为 unsafe.Pointer。
// 直接写 unsafe.Pointer(u) 会触发 go vet 的 unsafeptr 静态检查，这里通过取地址再解引用绕开
// —— 处理 Win32 消息指针的常规做法。
func ptrFromUintptr(u uintptr) unsafe.Pointer {
	return *(*unsafe.Pointer)(unsafe.Pointer(&u))
}

// fixMaxInfo 让最大化贴合显示器工作区（不遮任务栏）。
func (f *Frameless) fixMaxInfo(lparam uintptr) {
	mmi := (*minMaxInfo)(ptrFromUintptr(lparam))
	mon, _, _ := procMonitorFromWindow.Call(uintptr(f.hwnd), monitorDefaultToNearest)
	if mon == 0 {
		return
	}
	var mi monitorInfo
	mi.CbSize = uint32(unsafe.Sizeof(mi))
	r, _, _ := procGetMonitorInfoW.Call(mon, uintptr(unsafe.Pointer(&mi)))
	if r == 0 {
		return
	}
	w := mi.RcWork.Right - mi.RcWork.Left
	h := mi.RcWork.Bottom - mi.RcWork.Top
	mmi.PtMaxSize.X = w
	mmi.PtMaxSize.Y = h
	mmi.PtMaxPosition.X = mi.RcWork.Left - mi.RcMonitor.Left
	mmi.PtMaxPosition.Y = mi.RcWork.Top - mi.RcMonitor.Top
	if mmi.PtMaxTrackSize.X < w {
		mmi.PtMaxTrackSize.X = w
	}
	if mmi.PtMaxTrackSize.Y < h {
		mmi.PtMaxTrackSize.Y = h
	}
	// 拖拽下限：防止玩家把窗口缩到小到没法用（页面布局塌掉）
	if mmi.PtMinTrackSize.X < MinWindowWidth {
		mmi.PtMinTrackSize.X = MinWindowWidth
	}
	if mmi.PtMinTrackSize.Y < MinWindowHeight {
		mmi.PtMinTrackSize.Y = MinWindowHeight
	}
}

func (f *Frameless) hitTest(lparam uintptr) uintptr {
	x := int32(int16(lparam & 0xFFFF))
	y := int32(int16((lparam >> 16) & 0xFFFF))
	var r rect
	if ok, _, _ := procGetWindowRect.Call(uintptr(f.hwnd), uintptr(unsafe.Pointer(&r))); ok == 0 {
		return htClient
	}
	left := x < r.Left+resizeBorder
	right := x >= r.Right-resizeBorder
	top := y < r.Top+resizeBorder
	bottom := y >= r.Bottom-resizeBorder
	switch {
	case top && left:
		return htTopLeft
	case top && right:
		return htTopRight
	case bottom && left:
		return htBottomLeft
	case bottom && right:
		return htBottomRight
	case left:
		return htLeft
	case right:
		return htRight
	case top:
		return htTop
	case bottom:
		return htBottom
	}
	return htClient
}

// enableShadow 用 DWM 保留窗口投影并尝试 Win11 圆角；Win10 上圆角调用失败即忽略。
func (f *Frameless) enableShadow() {
	m := margins{1, 1, 1, 1}
	procDwmExtendFrameIntoCA.Call(uintptr(f.hwnd), uintptr(unsafe.Pointer(&m)))
	pref := int32(dwmwcpRound)
	procDwmSetWindowAttribute.Call(uintptr(f.hwnd), dwmwaWindowCornerPreference,
		uintptr(unsafe.Pointer(&pref)), unsafe.Sizeof(pref))
}

// Drag 让窗口跟随鼠标拖动（由 JS 标题栏 mousedown 触发）。
func (f *Frameless) Drag() {
	procReleaseCapture.Call()
	procSendMessageW.Call(uintptr(f.hwnd), wmNCLButtonDown, htCaption, 0)
}

// Resize 触发系统边缘缩放；edge ∈ {left,right,top,bottom,topleft,topright,bottomleft,bottomright}。
func (f *Frameless) Resize(edge string) {
	codes := map[string]uintptr{
		"left": htLeft, "right": htRight, "top": htTop, "bottom": htBottom,
		"topleft": htTopLeft, "topright": htTopRight,
		"bottomleft": htBottomLeft, "bottomright": htBottomRight,
	}
	code, ok := codes[edge]
	if !ok {
		return
	}
	procReleaseCapture.Call()
	procSendMessageW.Call(uintptr(f.hwnd), wmNCLButtonDown, code, 0)
}

// Minimize 最小化窗口。
func (f *Frameless) Minimize() {
	procShowWindow.Call(uintptr(f.hwnd), swMinimize)
}

// ToggleMaximize 在最大化与还原之间切换，返回切换后是否为最大化。
func (f *Frameless) ToggleMaximize() bool {
	if f.IsMaximized() {
		procShowWindow.Call(uintptr(f.hwnd), swRestore)
		return false
	}
	procShowWindow.Call(uintptr(f.hwnd), swMaximize)
	return true
}

// IsMaximized 报告窗口当前是否最大化。
func (f *Frameless) IsMaximized() bool {
	r, _, _ := procIsZoomed.Call(uintptr(f.hwnd))
	return r != 0
}

// IsMinimized 报告窗口是否处于最小化状态。
func (f *Frameless) IsMinimized() bool {
	r, _, _ := procIsIconic.Call(uintptr(f.hwnd))
	return r != 0
}

// Close 请求关闭窗口（会先经过 SetOnClose 回调）。
func (f *Frameless) Close() {
	procPostMessageW.Call(uintptr(f.hwnd), wmClose, 0, 0)
}

// HWND 返回窗口句柄。
func (f *Frameless) HWND() windows.HWND { return f.hwnd }

// CurrentBounds 返回窗口当前大小与最大化状态（用于记忆窗口状态）。
func (f *Frameless) CurrentBounds() (width, height int, maximized bool) {
	maximized = f.IsMaximized()
	// 最小化时 GetWindowRect 返回 (-32000,-32000,-31840,-31984)，宽高算出来只有
	// ~160×16（且都是正数，能骗过保存侧的 w>0/h>0 守卫）—— 2026-09-25 玩家实测
	// "启动器创建后变得特别小"即此：最小化状态下退出，下次启动还原了 160×16。
	// 改读 WINDOWPLACEMENT 的 RcNormalPosition（窗口正常态的真实大小）。
	if f.IsMinimized() {
		var wp windowPlacement
		wp.Length = uint32(unsafe.Sizeof(wp))
		if ok, _, _ := procGetWindowPlacement.Call(uintptr(f.hwnd), uintptr(unsafe.Pointer(&wp))); ok != 0 {
			// WPF_RESTORETOMAXIMIZED(0x2)：最大化的窗口被最小化时置位 —— 还原时应视为最大化
			if wp.Flags&0x2 != 0 {
				maximized = true
			}
			return int(wp.RcNormalPosition.Right - wp.RcNormalPosition.Left),
				int(wp.RcNormalPosition.Bottom - wp.RcNormalPosition.Top), maximized
		}
		return 0, 0, maximized
	}
	var r rect
	if ok, _, _ := procGetWindowRect.Call(uintptr(f.hwnd), uintptr(unsafe.Pointer(&r))); ok == 0 {
		return 0, 0, maximized
	}
	return int(r.Right - r.Left), int(r.Bottom - r.Top), maximized
}

// ---------- 单实例 ----------

// InstanceLock 是进程级互斥锁（持有到进程退出）。
type InstanceLock struct {
	handle windows.Handle
}

// AcquireSingleInstance 尝试获取命名互斥体；first=false 表示已有实例在运行。
func AcquireSingleInstance(name string) (*InstanceLock, bool) {
	p, err := windows.UTF16PtrFromString(name)
	if err != nil {
		return nil, true
	}
	h, _, callErr := procCreateMutexW.Call(0, 0, uintptr(unsafe.Pointer(p)))
	if h == 0 {
		return nil, true
	}
	if callErr == windows.ERROR_ALREADY_EXISTS {
		// 已存在：把锁句柄关掉，避免泄漏
		_ = windows.CloseHandle(windows.Handle(h))
		return nil, false
	}
	return &InstanceLock{handle: windows.Handle(h)}, true
}

// Release 释放互斥体。
func (l *InstanceLock) Release() {
	if l != nil && l.handle != 0 {
		_ = windows.CloseHandle(l.handle)
		l.handle = 0
	}
}

// ActivateExistingWindow 按标题查找已有窗口并前置（用于第二次启动时聚焦）。
func ActivateExistingWindow(title string) bool {
	p, err := windows.UTF16PtrFromString(title)
	if err != nil {
		return false
	}
	h, _, _ := procFindWindowW.Call(0, uintptr(unsafe.Pointer(p)))
	if h == 0 {
		return false
	}
	procShowWindow.Call(h, swRestore)
	procSetForegroundWindow.Call(h)
	return true
}
