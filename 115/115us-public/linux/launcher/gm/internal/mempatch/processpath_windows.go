//go:build windows

package mempatch

import (
	"fmt"
	"strings"
	"syscall"
	"unsafe"
)

// processpath_windows.go —— 按"主模块路径包含某段文字"找进程。
// 110 与 115 的客户端都叫 DFO.exe，必须靠路径区分（例如 110us / 115us）。

// MainModulePath 取某进程主模块（exe）的完整路径。
func MainModulePath(pid uint32) (string, error) {
	snap, err := snapshot(th32csSnapModule|th32csSnapModule32, pid)
	if err != nil {
		return "", err
	}
	defer closeHandle(snap)
	var entry moduleEntry32
	entry.Size = uint32(unsafe.Sizeof(entry))
	ret, _, callErr := procModule32FirstW.Call(uintptr(snap), uintptr(unsafe.Pointer(&entry)))
	if ret == 0 {
		return "", fmt.Errorf("枚举进程 %d 的模块失败：%v", pid, callErr)
	}
	return syscall.UTF16ToString(entry.ExePath[:]), nil
}

// listProcessIDs 返回名字匹配的所有进程号（大小写不敏感，可带或不带 .exe）。
func listProcessIDs(name string) ([]uint32, error) {
	snap, err := snapshot(th32csSnapProcess, 0)
	if err != nil {
		return nil, err
	}
	defer closeHandle(snap)
	want := strings.ToLower(strings.TrimSuffix(name, ".exe"))
	var out []uint32
	var entry processEntry32
	entry.Size = uint32(unsafe.Sizeof(entry))
	ret, _, err := procProcess32FirstW.Call(uintptr(snap), uintptr(unsafe.Pointer(&entry)))
	for ret != 0 {
		exe := strings.ToLower(strings.TrimSuffix(syscall.UTF16ToString(entry.ExeFile[:]), ".exe"))
		if exe == want {
			out = append(out, entry.ProcessID)
		}
		ret, _, err = procProcess32NextW.Call(uintptr(snap), uintptr(unsafe.Pointer(&entry)))
	}
	if len(out) == 0 {
		return nil, fmt.Errorf("没找到进程 %s：%v", name, err)
	}
	return out, nil
}

// FindProcessByPathContains 找名字匹配、且主模块路径包含 hint 的进程。
// hint 为空时返回第一个匹配的进程。
func FindProcessByPathContains(name, hint string) (uint32, string, error) {
	pids, err := listProcessIDs(name)
	if err != nil {
		return 0, "", err
	}
	lowered := strings.ToLower(hint)
	var fallback uint32
	var fallbackPath string
	for _, pid := range pids {
		path, pathErr := MainModulePath(pid)
		if pathErr != nil {
			if fallback == 0 {
				fallback = pid
			}
			continue
		}
		if fallback == 0 {
			fallback, fallbackPath = pid, path
		}
		if hint == "" || strings.Contains(strings.ToLower(path), lowered) {
			return pid, path, nil
		}
	}
	if hint == "" && fallback != 0 {
		return fallback, fallbackPath, nil
	}
	return 0, "", fmt.Errorf("找到 %d 个 %s，但主模块路径都不含 %q（例如 %s）", len(pids), name, hint, fallbackPath)
}
