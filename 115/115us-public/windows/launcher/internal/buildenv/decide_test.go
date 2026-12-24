package buildenv

import (
	"os"
	"path/filepath"
	"testing"
)

// TestCompileEnvPresent 钉住「源码同步之后走哪条路」的判据（业主 2026-10-05 口径）：
// **tools/go 与 tools/gopath/pkg/mod 同时存在**才算"本机已备齐编译环境"，才允许就地编译；
// 缺任何一件都算普通玩家，必须退回"按发布清单取回预编译程序"那条老路。
//
// 为什么这条判据必须有测试：它是"要不要在本机编译"的唯一闸门 —— 判松了会在玩家机器上偷偷
// 编译（业主硬性要求绝不允许），判紧了业主自己要的"手动更新后自动编译"就永远不触发。
func TestCompileEnvPresent(t *testing.T) {
	cases := []struct {
		name        string
		goExe       bool // tools/go/bin/go.exe
		modCache    bool // tools/gopath/pkg/mod
		wantPresent bool
	}{
		{"两件都在（开发者机器）", true, true, true},
		{"只有 Go 工具链（依赖缓存没下完）", true, false, false},
		{"只有依赖缓存（工具链缺失）", false, true, false},
		{"两件都没有（普通玩家）", false, false, false},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			root := t.TempDir()
			if c.goExe {
				mkfile(t, filepath.Join(root, "tools", "go", "bin", "go.exe"), "MZ")
			}
			if c.modCache {
				if err := os.MkdirAll(filepath.Join(root, "tools", "gopath", "pkg", "mod"), 0o755); err != nil {
					t.Fatal(err)
				}
			}
			if got := CompileEnvPresent(root); got != c.wantPresent {
				t.Fatalf("CompileEnvPresent = %v，want %v", got, c.wantPresent)
			}
		})
	}
	// 空包根：一律不能编（不能因为 root=="" 就出现"零条件通过"）。
	if CompileEnvPresent("") {
		t.Fatal("没有包根时 CompileEnvPresent 必须是 false")
	}
	// 目录冒充工具链也要判否（HaveGo 只看普通文件）：半截下载留下的目录不该被当成可用工具链。
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "tools", "go", "bin", "go.exe"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.MkdirAll(filepath.Join(root, "tools", "gopath", "pkg", "mod"), 0o755); err != nil {
		t.Fatal(err)
	}
	if CompileEnvPresent(root) {
		t.Fatal("go.exe 是目录时不该算'备齐编译环境'")
	}
}
