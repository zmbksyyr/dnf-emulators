package modkit

import (
	"context"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
)

// 本文件定位 Go 工具链并构造编译命令。
//
// 口径与启动器 internal/buildenv / internal/serverbuild 保持一致：**优先包内
// tools/go**，其次 PATH。服务端层 mod 需要就地编译服务端，找不到 Go 就必须
// 在安装前明确拒绝（而不是装完让操作者自己撞）。

// goToolchainCandidates 返回包内 Go 的可能位置。
func goToolchainCandidates() []string {
	exe := "go"
	if runtime.GOOS == "windows" {
		exe = "go.exe"
	}
	var out []string
	for _, root := range portableRoots() {
		out = append(out,
			filepath.Join(root, "tools", "go", "bin", exe),
			filepath.Join(root, "..", "tools", "go", "bin", exe),
		)
	}
	// 仓库布局：<root>/server 与 <root>/tools 是兄弟目录。
	if wd, err := os.Getwd(); err == nil {
		out = append(out, filepath.Join(wd, "..", "tools", "go", "bin", exe))
	}
	if goroot := os.Getenv("GOROOT"); goroot != "" {
		out = append(out, filepath.Join(goroot, "bin", exe))
	}
	return out
}

// goCommand 构造 go 命令。经 scriptCommand 走 proc（Windows 下隐藏控制台）。
func goCommand(ctx context.Context, goExe, dir string, args ...string) *exec.Cmd {
	return scriptCommand(ctx, goExe, args, dir)
}
