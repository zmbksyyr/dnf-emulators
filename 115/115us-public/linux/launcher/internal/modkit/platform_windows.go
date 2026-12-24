//go:build windows

package modkit

import (
	"context"
	"os"
	"os/exec"
	"path/filepath"

	"dfolauncher/internal/proc"
)

// clientProcesses 返回正在运行的 DFO.exe 进程号（Windows）。
// 用启动器既有的 proc.FindByName，口径与 modtool、启动器其它模块一致。
func clientProcesses() []int {
	return proc.FindByName("DFO.exe")
}

// pwshCandidates 返回包内便携 pwsh 的可能位置。
// 与 docs/modkit.md 的约定一致：工具放客户端工作区下的 tools/pwsh7。
func pwshCandidates() []string {
	var out []string
	for _, root := range portableRoots() {
		out = append(out,
			filepath.Join(root, "tools", "pwsh7", "pwsh.exe"),
			filepath.Join(root, "tools", "pwsh", "pwsh.exe"),
		)
	}
	return out
}

// scriptCommand 构造执行脚本的命令。
// 必须经 proc.CommandContext：pwsh 是控制台程序，直接 exec 会闪黑窗
// （启动器自己的规矩，见 internal/proc 的注释）。
func scriptCommand(ctx context.Context, exe string, args []string, dir string) *exec.Cmd {
	cmd := proc.CommandContext(ctx, exe, args...)
	cmd.Dir = dir
	return cmd
}

// portableRoots 返回"便携工具可能落位的根目录"。
func portableRoots() []string {
	var out []string
	if wd, err := os.Getwd(); err == nil {
		out = append(out, wd, filepath.Dir(wd))
	}
	if exe, err := os.Executable(); err == nil {
		d := filepath.Dir(exe)
		out = append(out, d, filepath.Dir(d))
	}
	return out
}
