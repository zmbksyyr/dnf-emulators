//go:build windows

package mempatch

import (
	"fmt"
	"strings"
	"syscall"
	"unsafe"
)

// os_windows.go —— 进程/模块枚举（W 版 API，路径是 UTF-16）。

// FindProcess 按可执行文件名找进程（不区分大小写）。
// clientPathHint 是"主模块路径必须包含"的提示串（例如 115us / 110us）。
// 110 与 115 的客户端进程都叫 DFO.exe，只按名字找可能挂错进程，所以默认要求按路径区分。
var clientPathHint = "115us"

// SetClientPathHint 设置进程路径提示；空串表示只按名字找。
func SetClientPathHint(hint string) { clientPathHint = hint }

// ClientPathHint 返回当前的路径提示。
func ClientPathHint() string { return clientPathHint }

func FindProcess(name string) (uint32, error) {
	if clientPathHint != "" {
		pid, _, err := FindProcessByPathContains(name, clientPathHint)
		if err == nil {
			return pid, nil
		}
		// 路径没匹配上（例如只开了 110，或没管理员权限读不到路径）时退回按名字找，并给出提示
		if pid, fallbackErr := findProcessByName(name); fallbackErr == nil {
			return pid, fmt.Errorf("注意：只按进程名找到了 %s(PID %d)，但它的路径不含 %q ——"+
				"要么挂的是另一个版本的客户端（用 -client-hint 指定），要么权限不够读不到它的模块路径（要用管理员身份跑）",
				name, pid, clientPathHint)
		}
		return 0, err
	}
	return findProcessByName(name)
}

// ProcessExists 按可执行文件名判断有没有进程在跑（在跑就返回它的 PID）。
func ProcessExists(name string) (uint32, bool) {
	pid, err := findProcessByName(name)
	return pid, err == nil
}

func findProcessByName(name string) (uint32, error) {
	snap, err := snapshot(th32csSnapProcess, 0)
	if err != nil {
		return 0, err
	}
	defer closeHandle(snap)

	var entry processEntry32
	entry.Size = uint32(unsafe.Sizeof(entry))
	ret, _, err := procProcess32FirstW.Call(uintptr(snap), uintptr(unsafe.Pointer(&entry)))
	if ret == 0 {
		return 0, fmt.Errorf("Process32FirstW 失败：%v", err)
	}
	for {
		exe := syscall.UTF16ToString(entry.ExeFile[:])
		if strings.EqualFold(exe, name) {
			return entry.ProcessID, nil
		}
		ret, _, _ = procProcess32NextW.Call(uintptr(snap), uintptr(unsafe.Pointer(&entry)))
		if ret == 0 {
			break
		}
	}
	return 0, fmt.Errorf("没有找到进程 %s（游戏还没启动？）", name)
}

// moduleBase 取目标进程里主模块的基址。
func moduleBase(pid uint32, exeName string) (uint64, error) {
	snap, err := snapshot(th32csSnapModule|th32csSnapModule32, pid)
	if err != nil {
		return 0, err
	}
	defer closeHandle(snap)

	var entry moduleEntry32
	entry.Size = uint32(unsafe.Sizeof(entry))
	ret, _, err := procModule32FirstW.Call(uintptr(snap), uintptr(unsafe.Pointer(&entry)))
	if ret == 0 {
		return 0, fmt.Errorf("Module32FirstW 失败：%v", err)
	}
	for {
		path := syscall.UTF16ToString(entry.ExePath[:])
		if strings.HasSuffix(strings.ToLower(path), strings.ToLower(exeName)) {
			return uint64(entry.ModBaseAddr), nil
		}
		ret, _, _ = procModule32NextW.Call(uintptr(snap), uintptr(unsafe.Pointer(&entry)))
		if ret == 0 {
			break
		}
	}
	return 0, fmt.Errorf("没有在进程里找到主模块 %s", exeName)
}

// processAliveHandle 判断句柄对应的进程是否还在运行。
func processAliveHandle(handle syscall.Handle) bool { return processAlive(handle) }
