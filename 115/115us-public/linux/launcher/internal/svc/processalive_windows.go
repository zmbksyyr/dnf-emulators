//go:build windows

package svc

import "golang.org/x/sys/windows"

// processAlive 报告该 PID 是否仍然存在。
//
// 为什么不能用 os.FindProcess：它在 Windows 上**总是成功**（只查进程表副本、不发信号），
// 因此判不出"进程已退出"。这里用 OpenProcess 直接问内核；拿到句柄即存活。
func processAlive(pid int) bool {
	if pid <= 0 {
		return false
	}
	h, err := windows.OpenProcess(windows.PROCESS_QUERY_LIMITED_INFORMATION, false, uint32(pid))
	if err != nil {
		return false
	}
	windows.CloseHandle(h)
	return true
}
