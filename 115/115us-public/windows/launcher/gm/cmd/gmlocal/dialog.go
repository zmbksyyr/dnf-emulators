// [115US-NEW:gmlocal] 二开新增（上游基线无此文件）
package main

// Native dialogs run on their own pinned STA thread, outside WebView2 callbacks.
import (
	"fmt"
	"os"
	"path/filepath"
	"runtime"
	"syscall"
	"unsafe"

	"golang.org/x/sys/windows"
)

var (
	folderOLE32          = windows.NewLazySystemDLL("ole32.dll")
	folderCoInitialize   = folderOLE32.NewProc("CoInitializeEx")
	folderCoUninitialize = folderOLE32.NewProc("CoUninitialize")
	folderCoCreate       = folderOLE32.NewProc("CoCreateInstance")
	folderCoTaskFree     = folderOLE32.NewProc("CoTaskMemFree")
	folderDialogCLSID    = windows.GUID{Data1: 0xdc1c5a9c, Data2: 0xe88a, Data3: 0x4dde, Data4: [8]byte{0xa5, 0xa1, 0x60, 0xf8, 0x2a, 0x20, 0xae, 0xf7}}
	folderDialogIID      = windows.GUID{Data1: 0xd57c7288, Data2: 0xd4ad, Data3: 0x4768, Data4: [8]byte{0xbe, 0x02, 0x9d, 0x96, 0x95, 0x32, 0xd9, 0x60}}
)

// pickFolder returns cancellation separately from an actual dialog failure.
// The caller must start a worker goroutine before entering this modal function.
func pickFolder(hwnd windows.HWND, title string) (dir string, cancel bool, err error) {
	runtime.LockOSThread()
	defer runtime.UnlockOSThread()
	// COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE. The previous 0x5
	// selected MTA, conflicting with WebView2's STA and causing 0x80010106.
	hr, _, _ := folderCoInitialize.Call(0, 0x2|0x4)
	if int32(hr) < 0 {
		return "", false, fmt.Errorf("初始化目录窗口失败: 0x%08x", uint32(hr))
	}
	// Both S_OK and S_FALSE require a matching CoUninitialize on this thread.
	defer folderCoUninitialize.Call()

	var dialog unsafe.Pointer
	hr, _, _ = folderCoCreate.Call(
		uintptr(unsafe.Pointer(&folderDialogCLSID)), 0, 1,
		uintptr(unsafe.Pointer(&folderDialogIID)), uintptr(unsafe.Pointer(&dialog)))
	if int32(hr) < 0 || dialog == nil {
		return "", false, fmt.Errorf("创建目录窗口失败: 0x%08x", uint32(hr))
	}
	vtbl := *(**[29]uintptr)(dialog)
	call := func(index int, args ...uintptr) uintptr {
		full := append([]uintptr{uintptr(dialog)}, args...)
		result, _, _ := syscall.SyscallN(vtbl[index], full...)
		return result
	}
	// COM interface pointers must use IUnknown::Release, not CoTaskMemFree.
	defer call(2)

	wtitle, err := windows.UTF16PtrFromString(title)
	if err != nil {
		return "", false, err
	}
	hr = call(17, uintptr(unsafe.Pointer(wtitle)))
	runtime.KeepAlive(wtitle)
	if int32(hr) < 0 {
		return "", false, fmt.Errorf("设置目录窗口标题失败: 0x%08x", uint32(hr))
	}
	var options uint32
	if hr = call(10, uintptr(unsafe.Pointer(&options))); int32(hr) < 0 {
		return "", false, fmt.Errorf("读取目录窗口选项失败: 0x%08x", uint32(hr))
	}
	// FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM: only local filesystem paths.
	if hr = call(9, uintptr(options)|0x20|0x40); int32(hr) < 0 {
		return "", false, fmt.Errorf("设置目录窗口选项失败: 0x%08x", uint32(hr))
	}
	hr = call(3, uintptr(hwnd))
	if uint32(hr) == 0x800704c7 {
		return "", true, nil
	}
	if int32(hr) < 0 {
		return "", false, fmt.Errorf("打开目录窗口失败: 0x%08x", uint32(hr))
	}

	var item unsafe.Pointer
	if hr = call(20, uintptr(unsafe.Pointer(&item))); int32(hr) < 0 || item == nil {
		return "", false, fmt.Errorf("读取所选目录失败: 0x%08x", uint32(hr))
	}
	itemVtbl := *(**[8]uintptr)(item)
	defer syscall.SyscallN(itemVtbl[2], uintptr(item))

	var name *uint16
	hr, _, _ = syscall.SyscallN(itemVtbl[5], uintptr(item), 0x80028000, uintptr(unsafe.Pointer(&name)))
	if int32(hr) < 0 || name == nil {
		return "", false, fmt.Errorf("读取目录路径失败: 0x%08x", uint32(hr))
	}
	// Only the allocated filename string is freed with CoTaskMemFree.
	defer folderCoTaskFree.Call(uintptr(unsafe.Pointer(name)))
	dir = windows.UTF16PtrToString(name)
	if dir == "" {
		return "", false, fmt.Errorf("所选目录路径为空")
	}
	dir, err = filepath.Abs(dir)
	if err != nil {
		return "", false, err
	}
	info, err := os.Stat(dir)
	if err != nil || !info.IsDir() {
		return "", false, fmt.Errorf("目录不可用: %s", dir)
	}
	return dir, false, nil
}
