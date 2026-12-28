//go:build !windows

package modkit

import (
	"context"
	"os/exec"
	"path/filepath"
)

// clientProcesses 在非 Windows 上不适用（本项目的客户端只有 Windows 版）。
func clientProcesses() []int { return nil }

// pwshCandidates 在非 Windows 上只探测常见的绝对位置。
func pwshCandidates() []string {
	return []string{"/usr/bin/pwsh", "/usr/local/bin/pwsh"}
}

// scriptCommand 在非 Windows 上直接执行。
func scriptCommand(ctx context.Context, exe string, args []string, dir string) *exec.Cmd {
	// 不隐藏：本文件只在非 Windows 构建里编译（隐藏实现在 platform_windows.go），
	// 而"裸 exec 会弹黑框"是 Windows 控制台独有的现象。
	cmd := exec.CommandContext(ctx, exe, args...)
	cmd.Dir = dir
	return cmd
}

// portableRoots 非 Windows 下没有便携目录约定。
func portableRoots() []string { return []string{filepath.Clean(".")} }
