package win32

import (
	"errors"
	"unsafe"

	"golang.org/x/sys/windows"
)

// 文件夹选择对话框（SHBrowseForFolderW）。
// 说明：M2 采用传统 Shell 对话框（代码量小、依赖少）；
// 若后续需要现代 IFileOpenDialog 样式，在 M5 打磨阶段替换本实现即可。
const (
	bifReturnOnlyFSDirs = 0x0001
	bifEditBox          = 0x0010
	bifNewDialogStyle   = 0x0040
)

type browseInfoW struct {
	HwndOwner      uintptr
	PidlRoot       uintptr
	PszDisplayName *uint16
	LpszTitle      *uint16
	UlFlags        uint32
	Lpfn           uintptr
	LParam         uintptr
	IImage         int32
}

var (
	shell32  = windows.NewLazySystemDLL("shell32.dll")
	ole32    = windows.NewLazySystemDLL("ole32.dll")
	comdlg32 = windows.NewLazySystemDLL("comdlg32.dll")

	procSHBrowseForFolderW   = shell32.NewProc("SHBrowseForFolderW")
	procSHGetPathFromIDListW = shell32.NewProc("SHGetPathFromIDListW")
	procCoInitializeEx       = ole32.NewProc("CoInitializeEx")
	procCoTaskMemFree        = ole32.NewProc("CoTaskMemFree")
	procMessageBoxW          = user32.NewProc("MessageBoxW")
)

// 消息框按钮与图标常量（供 MessageBox 使用）。
const (
	MBOK           = 0x00000000
	MBYesNoCancel  = 0x00000003
	MBIconError    = 0x00000010
	MBIconQuestion = 0x00000020
	MBIconWarning  = 0x00000030
	IDYes          = 6
	IDNo           = 7
	IDCancel       = 2
)

// MessageBox 显示系统消息框，返回用户选择（IDYes / IDNo / IDCancel 等）。
func MessageBox(owner windows.HWND, text, caption string, flags uint32) int32 {
	t, err1 := windows.UTF16PtrFromString(text)
	c, err2 := windows.UTF16PtrFromString(caption)
	if err1 != nil || err2 != nil {
		return 0
	}
	r, _, _ := procMessageBoxW.Call(uintptr(owner),
		uintptr(unsafe.Pointer(t)), uintptr(unsafe.Pointer(c)), uintptr(flags))
	return int32(r)
}

// ---------- 文件选择（选择 DFO.exe / 导出存档的"另存为"） ----------

const (
	ofnPathMustExist   = 0x00000800
	ofnFileMustExist   = 0x00001000
	ofnExplorer        = 0x00080000
	ofnOverwritePrompt = 0x00000002
	ofnNoChangeDir     = 0x00000008
	ofnHideReadOnly    = 0x00000004
)

type openFileNameW struct {
	LStructSize       uint32
	HwndOwner         uintptr
	HInstance         uintptr
	LpstrFilter       *uint16
	LpstrCustomFilter *uint16
	NMaxCustFilter    uint32
	NFilterIndex      uint32
	LpstrFile         *uint16
	NMaxFile          uint32
	LpstrFileTitle    *uint16
	NMaxFileTitle     uint32
	LpstrInitialDir   *uint16
	LpstrTitle        *uint16
	Flags             uint32
	NFileOffset       uint16
	NFileExtension    uint16
	LpstrDefExt       *uint16
	LCustData         uintptr
	LpfnHook          uintptr
	LpTemplateName    *uint16
	PvReserved        uintptr
	DwReserved        uint32
	FlagsEx           uint32
}

var procGetOpenFileNameW = comdlg32.NewProc("GetOpenFileNameW")
var procGetSaveFileNameW = comdlg32.NewProc("GetSaveFileNameW")

// FileFilter 描述一对"显示名 | 通配符"。
type FileFilter struct{ Label, Pattern string }

// PickFile 弹出文件选择对话框；返回空字符串表示用户取消。
func PickFile(owner windows.HWND, title string, initialDir string, filters ...FileFilter) (string, error) {
	return pickFileName(procGetOpenFileNameW, owner, title, initialDir,
		ofnPathMustExist|ofnFileMustExist|ofnExplorer, "", filters)
}

// PickSaveFile 弹出"另存为"对话框；返回空字符串表示用户取消。
//
// 与 PickFile 的差别只有三处（都写在参数里，不另起一份结构体）：
//   - 走 GetSaveFileNameW（同一个 OPENFILENAMEW 结构体，微软就是这么设计的）；
//   - 不带 OFN_FILEMUSTEXIST / OFN_PATHMUSTEXIST：目标**不应该**存在（存档导出就是"写一份新文件"），
//     带 OFN_OVERWRITEPROMPT 让"确实想覆盖已有文件"的玩家自己确认；
//   - 带 defaultExt（例："sqlite3"）：玩家只打个名字时系统按它补扩展名，
//     免得导出一个没后缀的文件、双击打不开。
//
// 工程约束：对话框是**模态**的，会阻塞当前线程直到玩家选完。调用方必须用 HandleAsync
// 注册 RPC（否则 WebView2 的 UI 线程会被卡住，窗口看起来像死了）。
func PickSaveFile(owner windows.HWND, title, initialDir, defaultName, defaultExt string, filters ...FileFilter) (string, error) {
	return pickFileName(procGetSaveFileNameW, owner, title, initialDir,
		ofnOverwritePrompt|ofnExplorer|ofnNoChangeDir|ofnHideReadOnly, defaultExt, filters)
}

// pickFileName 是打开/另存为两个对话框的共同实现。
func pickFileName(proc *windows.LazyProc, owner windows.HWND, title, initialDir string, flags uint32, defaultExt string, filters []FileFilter) (string, error) {
	buf := make([]uint16, 4096)
	filter := buildFilter(filters)
	titlePtr, _ := windows.UTF16PtrFromString(title)
	dirPtr, _ := windows.UTF16PtrFromString(initialDir)
	extPtr, _ := windows.UTF16PtrFromString(defaultExt)

	ofn := openFileNameW{
		LStructSize:     uint32(unsafe.Sizeof(openFileNameW{})),
		HwndOwner:       uintptr(owner),
		LpstrFilter:     &filter[0],
		LpstrFile:       &buf[0],
		NMaxFile:        uint32(len(buf)),
		LpstrInitialDir: dirPtr,
		LpstrTitle:      titlePtr,
		LpstrDefExt:     extPtr,
		Flags:           flags,
	}
	r, _, _ := proc.Call(uintptr(unsafe.Pointer(&ofn)))
	if r == 0 {
		return "", nil // 取消
	}
	return windows.UTF16ToString(buf), nil
}

func buildFilter(filters []FileFilter) []uint16 {
	var out []uint16
	push := func(s string) {
		u, _ := windows.UTF16FromString(s)
		out = append(out, u[:len(u)-1]...)
		out = append(out, 0)
	}
	for _, f := range filters {
		push(f.Label)
		push(f.Pattern)
	}
	// 收尾的双 NUL：即使 filters 为空也必须给够两个（调用方会取 &out[0]，
	// 长度不足会 panic；只给一个 NUL 时 Windows 会继续往后读内存）。
	out = append(out, 0, 0)
	return out
}

// PickFolder 弹出文件夹选择对话框；返回空字符串表示用户取消。
// owner 为宿主窗口句柄（可为 0）；title 为对话框上方的提示文字。
func PickFolder(owner windows.HWND, title string) (string, error) {
	// BIF_NEWDIALOGSTYLE 需要 COM 已初始化；WebView2 通常已完成初始化，
	// 这里做一次幂等调用兜底（已初始化时返回 S_FALSE，忽略即可）。
	procCoInitializeEx.Call(0, 2 /* COINIT_APARTMENTTHREADED */)

	titlePtr, err := windows.UTF16PtrFromString(title)
	if err != nil {
		return "", err
	}
	display := make([]uint16, windows.MAX_PATH+2)
	bi := browseInfoW{
		HwndOwner:      uintptr(owner),
		PszDisplayName: &display[0],
		LpszTitle:      titlePtr,
		UlFlags:        bifReturnOnlyFSDirs | bifNewDialogStyle | bifEditBox,
	}
	pidl, _, callErr := procSHBrowseForFolderW.Call(uintptr(unsafe.Pointer(&bi)))
	if pidl == 0 {
		if isRealErr(callErr) {
			return "", errors.New("无法打开文件夹选择对话框：" + callErr.Error())
		}
		return "", nil // 用户取消
	}
	defer procCoTaskMemFree.Call(pidl)

	buf := make([]uint16, windows.MAX_PATH+2)
	ok, _, _ := procSHGetPathFromIDListW.Call(pidl, uintptr(unsafe.Pointer(&buf[0])))
	if ok == 0 {
		return "", errors.New("无法解析所选文件夹路径")
	}
	return windows.UTF16ToString(buf), nil
}
