// [115US-NEW:gmlocal] 二开新增（上游基线无此文件）
package main

// 无边框窗口：从根模块 internal/win32/frameless.go 忠实提炼的单文件版
//（gm 模块不能 import 根模块 internal 包）。去掉工作区居中/窗口状态记忆，
// 保留样式改造、子类化、缩放命中、DWM 投影、拖动与按钮。

import (
	"errors"
	"fmt"
	"sync"
	"syscall"
	"unsafe"

	"golang.org/x/sys/windows"
)

var (
	gwlStyle    int32 = -16
	gwlpWndProc int32 = -4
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

	resizeBorder = 6
)

var (
	user32   = windows.NewLazySystemDLL("user32.dll")
	dwmapi   = windows.NewLazySystemDLL("dwmapi.dll")
	kernel32 = windows.NewLazySystemDLL("kernel32.dll")

	procCallWindowProcW      = user32.NewProc("CallWindowProcW")
	procGetWindowLongPtrW    = user32.NewProc("GetWindowLongPtrW")
	procSetWindowLongPtrW    = user32.NewProc("SetWindowLongPtrW")
	procSetWindowPos         = user32.NewProc("SetWindowPos")
	procSendMessageW         = user32.NewProc("SendMessageW")
	procPostMessageW         = user32.NewProc("PostMessageW")
	procReleaseCapture       = user32.NewProc("ReleaseCapture")
	procShowWindow           = user32.NewProc("ShowWindow")
	procIsZoomed             = user32.NewProc("IsZoomed")
	procIsIconic             = user32.NewProc("IsIconic")
	procMonitorFromWindow    = user32.NewProc("MonitorFromWindow")
	procGetMonitorInfoW      = user32.NewProc("GetMonitorInfoW")
	procGetWindowRect        = user32.NewProc("GetWindowRect")
	procDwmExtendFrameIntoCA = dwmapi.NewProc("DwmExtendFrameIntoClientArea")
	procDwmSetWindowAttr     = dwmapi.NewProc("DwmSetWindowAttribute")
	procCreateMutexW         = kernel32.NewProc("CreateMutexW")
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

const minWindowWidth = 960
const minWindowHeight = 540

type margins struct{ LeftWidth, RightWidth, TopHeight, BottomHeight int32 }

// frameless 管理一个无边框窗口的附加行为。
type frameless struct {
	hwnd     windows.HWND
	origProc uintptr
	callback uintptr

	mu      sync.Mutex
	onClose func() bool
}

func isRealErr(err error) bool {
	if err == nil {
		return false
	}
	if errno, ok := err.(syscall.Errno); ok {
		return errno != 0
	}
	return true
}

// applyFrameless 把已创建的窗口改造成无边框窗口。
func applyFrameless(hwnd windows.HWND) (*frameless, error) {
	if hwnd == 0 {
		return nil, errors.New("win32: nil hwnd")
	}
	f := &frameless{hwnd: hwnd}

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

func (f *frameless) SetOnClose(fn func() bool) {
	f.mu.Lock()
	f.onClose = fn
	f.mu.Unlock()
}

func (f *frameless) callOrig(hwnd, msg, wparam, lparam uintptr) uintptr {
	r, _, _ := procCallWindowProcW.Call(f.origProc, hwnd, msg, wparam, lparam)
	return r
}

func (f *frameless) wndProc(hwnd, msg, wparam, lparam uintptr) uintptr {
	switch msg {
	case wmNCCalcSize:
		if wparam != 0 {
			return 0
		}
		return f.callOrig(hwnd, msg, wparam, lparam)
	case wmNCACTIVATE:
		return 1
	case wmGetMinMaxInfo:
		r := f.callOrig(hwnd, msg, wparam, lparam)
		f.fixMaxInfo(lparam)
		return r
	case wmNCHitTest:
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

func ptrFromUintptr(u uintptr) unsafe.Pointer {
	return *(*unsafe.Pointer)(unsafe.Pointer(&u))
}

func (f *frameless) fixMaxInfo(lparam uintptr) {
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
	if mmi.PtMinTrackSize.X < minWindowWidth {
		mmi.PtMinTrackSize.X = minWindowWidth
	}
	if mmi.PtMinTrackSize.Y < minWindowHeight {
		mmi.PtMinTrackSize.Y = minWindowHeight
	}
}

func (f *frameless) hitTest(lparam uintptr) uintptr {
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

func (f *frameless) enableShadow() {
	m := margins{1, 1, 1, 1}
	procDwmExtendFrameIntoCA.Call(uintptr(f.hwnd), uintptr(unsafe.Pointer(&m)))
	pref := int32(dwmwcpRound)
	procDwmSetWindowAttr.Call(uintptr(f.hwnd), dwmwaWindowCornerPreference,
		uintptr(unsafe.Pointer(&pref)), unsafe.Sizeof(pref))
}

func (f *frameless) Drag() {
	procReleaseCapture.Call()
	procSendMessageW.Call(uintptr(f.hwnd), wmNCLButtonDown, htCaption, 0)
}

func (f *frameless) Minimize() {
	procShowWindow.Call(uintptr(f.hwnd), swMinimize)
}

func (f *frameless) ToggleMaximize() {
	if r, _, _ := procIsZoomed.Call(uintptr(f.hwnd)); r != 0 {
		procShowWindow.Call(uintptr(f.hwnd), swRestore)
	} else {
		procShowWindow.Call(uintptr(f.hwnd), swMaximize)
	}
}

func (f *frameless) Close() {
	procPostMessageW.Call(uintptr(f.hwnd), wmClose, 0, 0)
}

func (f *frameless) HWND() windows.HWND { return f.hwnd }

// ---------- 单实例 ----------

type instanceLock struct{ handle windows.Handle }

func acquireSingleInstance(name string) (*instanceLock, bool) {
	p, err := windows.UTF16PtrFromString(name)
	if err != nil {
		return nil, true
	}
	h, _, callErr := procCreateMutexW.Call(0, 0, uintptr(unsafe.Pointer(p)))
	if h == 0 {
		return nil, true
	}
	if callErr == windows.ERROR_ALREADY_EXISTS {
		_ = windows.CloseHandle(windows.Handle(h))
		return nil, false
	}
	return &instanceLock{handle: windows.Handle(h)}, true
}
