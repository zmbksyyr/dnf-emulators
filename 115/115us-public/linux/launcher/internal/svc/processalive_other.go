//go:build !windows

package svc

import (
	"errors"
	"syscall"
)

// processAlive 报告该 PID 是否仍然存在（POSIX：信号 0 只做权限/存在性检查，不真的投递）。
//
// EPERM 说明进程存在但当前用户无权对它发信号 —— 也算"活着"，不能据此判定陈旧。
func processAlive(pid int) bool {
	if pid <= 0 {
		return false
	}
	err := syscall.Kill(pid, 0)
	return err == nil || errors.Is(err, syscall.EPERM)
}
