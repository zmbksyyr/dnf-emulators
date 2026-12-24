//go:build windows

package mempatch

import (
	"errors"
	"fmt"
	"syscall"
	"unsafe"
)

// elevate_windows.go —— 权限相关：
// 游戏常常是以管理员身份启动的（启动器需要写 PG 数据/端口），此时普通权限的工具
// 连 OpenProcess 都会被拒（Access is denied）。这里提供"是否已提权"与"以管理员身份重启"。

// ErrAccessDenied 表示打开目标进程被拒（通常因为对方是更高完整性级别）。
var ErrAccessDenied = errors.New("访问被拒：目标进程权限更高")

var (
	advapi32                = syscall.NewLazyDLL("advapi32.dll")
	shell32                 = syscall.NewLazyDLL("shell32.dll")
	procOpenProcessToken    = advapi32.NewProc("OpenProcessToken")
	procGetTokenInformation = advapi32.NewProc("GetTokenInformation")
	procShellExecuteW       = shell32.NewProc("ShellExecuteW")
)

const (
	tokenQuery            = 0x0008
	tokenElevation        = 20   // TokenElevation
	tokenAdjustPrivileges = 0x20 // TOKEN_ADJUST_PRIVILEGES
	swShownormal          = 1
)

type tokenElevationInfo struct {
	TokenIsElevated uint32
}

// EnableDebugPrivilege 尽力打开 SeDebugPrivilege：提权后它能让本进程访问任何进程，
// 绕过目标自身的 DACL。失败不影响后续（普通权限下本来就没有这个特权）。
func EnableDebugPrivilege() error {
	name, err := syscall.UTF16PtrFromString("SeDebugPrivilege")
	if err != nil {
		return err
	}
	var token syscall.Handle
	ret, _, _ := procOpenProcessToken.Call(uintptr(currentProcess()),
		uintptr(tokenAdjustPrivileges|tokenQuery), uintptr(unsafe.Pointer(&token)))
	if ret == 0 {
		return fmt.Errorf("OpenProcessToken 失败")
	}
	defer closeHandle(token)

	type luid struct {
		LowPart  uint32
		HighPart int32
	}
	type luidAndAttributes struct {
		Luid       luid
		Attributes uint32
	}
	var luidValue luid
	lookup, _, _ := advapi32.NewProc("LookupPrivilegeValueW").Call(0,
		uintptr(unsafe.Pointer(name)), uintptr(unsafe.Pointer(&luidValue)))
	if lookup == 0 {
		return fmt.Errorf("LookupPrivilegeValueW 失败")
	}
	request := luidAndAttributes{Luid: luidValue, Attributes: 0x00000002} // SE_PRIVILEGE_ENABLED
	ret, _, callErr := advapi32.NewProc("AdjustTokenPrivileges").Call(
		uintptr(token), 0, uintptr(unsafe.Pointer(&request)), 0, 0, 0)
	if ret == 0 {
		return fmt.Errorf("AdjustTokenPrivileges 失败：%v", callErr)
	}
	return nil
}

// IsElevated 判断当前进程是否以管理员身份运行。
func IsElevated() bool {
	var token syscall.Handle
	ret, _, _ := procOpenProcessToken.Call(
		uintptr(currentProcess()), uintptr(tokenQuery), uintptr(unsafe.Pointer(&token)))
	if ret == 0 {
		return false
	}
	defer closeHandle(token)
	var info tokenElevationInfo
	var size uint32
	ret, _, _ = procGetTokenInformation.Call(uintptr(token), uintptr(tokenElevation),
		uintptr(unsafe.Pointer(&info)), uintptr(unsafe.Sizeof(info)), uintptr(unsafe.Pointer(&size)))
	if ret == 0 {
		return false
	}
	return info.TokenIsElevated != 0
}

// RelaunchElevated 以管理员身份重新启动本程序（会弹 UAC）。
// params 是命令行参数（不含 exe 路径）。调用方在成功后应当退出当前实例。
func RelaunchElevated(params string) error {
	exe, err := executablePath()
	if err != nil {
		return err
	}
	verb, _ := syscall.UTF16PtrFromString("runas")
	file, _ := syscall.UTF16PtrFromString(exe)
	args, _ := syscall.UTF16PtrFromString(params)
	ret, _, callErr := procShellExecuteW.Call(0,
		uintptr(unsafe.Pointer(verb)), uintptr(unsafe.Pointer(file)), uintptr(unsafe.Pointer(args)),
		0, uintptr(swShownormal))
	// ShellExecuteW 返回值 <= 32 表示失败
	if ret <= 32 {
		if ret == 5 {
			return fmt.Errorf("提权被拒绝（UAC 被取消？）")
		}
		return fmt.Errorf("请求提权失败（ShellExecuteW 返回 %d）：%v", ret, callErr)
	}
	return nil
}
