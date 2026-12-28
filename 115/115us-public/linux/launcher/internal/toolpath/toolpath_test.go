package toolpath

import (
	"os"
	"path/filepath"
	"testing"
)

// 造两种布局：标准（<root>/tools/...）与"上移一层"（<root>/../tools/...）。
func writeFile(t *testing.T, path, content string) {
	t.Helper()
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, []byte(content), 0o644); err != nil {
		t.Fatal(err)
	}
}

// 样本用便携 Go（GoExe）：布局解析的规则与具体工具无关，而业主 2026-10-05 决策
// 「彻底移除 pgsql 支持」之后 tools/ 里只剩 Go 与 gopath（没有数据库运行时）。

func TestStandardLayoutWins(t *testing.T) {
	root := t.TempDir()
	writeFile(t, filepath.Join(root, "tools", "go", "bin", "go.exe"), "std")
	writeFile(t, filepath.Join(root, "..", "tools", "go", "bin", "go.exe"), "moved")

	if got := GoExe(root); got != filepath.Join(root, "tools", "go", "bin", "go.exe") {
		t.Errorf("标准布局应优先，实际 %q", got)
	}
}

// 实测布局：整个 tools 被移到上一层（<root>/../tools）。
func TestMovedUpOneLevelLayout(t *testing.T) {
	parent := t.TempDir()
	root := filepath.Join(parent, "115")
	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	writeFile(t, filepath.Join(parent, "tools", "go", "bin", "go.exe"), "go")
	writeFile(t, filepath.Join(parent, "tools", "gopath", "pkg", "mod", "x.txt"), "mod")

	if got := GoExe(root); got != filepath.Join(parent, "tools", "go", "bin", "go.exe") {
		t.Errorf("Go 应回退到上一层，实际 %q", got)
	}
	if got := Gopath(root); got != filepath.Join(parent, "tools", "gopath") {
		t.Errorf("Gopath 应回退到上一层，实际 %q", got)
	}
}

// 半成品 <root>/tools（例如启动器补下载只留了 .part / gopath）不能压过上一层那份完整的运行环境。
func TestPartialStandardDirDoesNotShadowMovedOne(t *testing.T) {
	parent := t.TempDir()
	root := filepath.Join(parent, "115")
	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	writeFile(t, filepath.Join(root, "tools", "gopath", "pkg", "mod", "x.txt"), "half") // 有 tools/，但没有 go
	writeFile(t, filepath.Join(parent, "tools", "go", "bin", "go.exe"), "moved")

	if got := GoExe(root); got != filepath.Join(parent, "tools", "go", "bin", "go.exe") {
		t.Errorf("应以「目标文件是否存在」判断，实际 %q", got)
	}
	// 但 gopath 只在上层存在时也要能找到上层的；标准位置里那个存在就用标准的
	if got := Gopath(root); got != filepath.Join(root, "tools", "gopath") {
		t.Errorf("标准位置存在的子路径应优先，实际 %q", got)
	}
}

// DFO_TOOLS 显式指定时优先（存在才认）。
func TestDFOToolsOverride(t *testing.T) {
	root := t.TempDir()
	writeFile(t, filepath.Join(root, "tools", "go", "bin", "go.exe"), "std")
	ext := t.TempDir()
	writeFile(t, filepath.Join(ext, "go", "bin", "go.exe"), "ext")

	t.Setenv("DFO_TOOLS", ext)
	if got := GoExe(root); got != filepath.Join(ext, "go", "bin", "go.exe") {
		t.Errorf("DFO_TOOLS 应优先，实际 %q", got)
	}

	// 指向不存在的位置时忽略它，回到标准布局
	t.Setenv("DFO_TOOLS", filepath.Join(ext, "nope"))
	if got := GoExe(root); got != filepath.Join(root, "tools", "go", "bin", "go.exe") {
		t.Errorf("DFO_TOOLS 不存在时应忽略，实际 %q", got)
	}
}

// 都没有时给出标准位置（保持既有错误信息与落点）。
func TestFallbackToStandardPath(t *testing.T) {
	root := t.TempDir()
	want := filepath.Join(root, "tools", "go", "bin", "go.exe")
	if got := GoExe(root); got != want {
		t.Errorf("都没找到时应给标准位置 %q，实际 %q", want, got)
	}
	if got := In(""); got != "" {
		t.Errorf("空 root 应返回空串，实际 %q", got)
	}
}

// TestScriptLayouts 已随 toolpath.Script 一并删除（2026-10-05 业主决策"没有 python、
// 不要有回退路线了"）：那个函数只为"在三个位置找 .py 辅助脚本"而存在，停止链路改为只调
// Go 编排、体检也不再校验脚本存在性之后它就没有调用方了。
//
// 同批删掉的还有 PgBin（PostgreSQL 便携运行时目录）：业主 2026-10-05 决策「彻底移除
// pgsql 支持」之后 tools/ 里不再有数据库运行时，上面这几条布局用例改用 GoExe 作样本。
