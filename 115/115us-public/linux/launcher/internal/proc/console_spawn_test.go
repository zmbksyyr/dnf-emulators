package proc

import (
	"context"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
	"strings"
	"testing"
)

// 本测试把"不许出现黑框"这条约束锁死（2026-10-04 用户要求：所有 cmd 窗口都隐藏启动）。
//
// 背景：启动器是 windowsgui 子系统程序（自己没有控制台），一旦用裸 exec.Command 拉起
// **控制台程序**（go build、pg_ctl、probe.exe、汉化宿主…），Windows 就会给它新建一个
// 可见控制台 —— 玩家看到黑框。go build 那种还会在整个编译期间一直挂着。
//
// 规则：源码里每个 exec.Command / exec.CommandContext 调用点，必须满足其一
//   - 同一行/紧邻两行内出现 proc.Hide / proc.Command / proc.CommandContext / hideWindow；或
//   - 紧邻一行带注释标记 `不隐藏：`（说明目标为什么不需要隐藏，例如 GUI 子系统程序）。
//
// 为什么要这条测试而不是靠 review：漏一处的表现只是"偶尔闪个黑框"，在开发机上根本注意不到，
// 而玩家会当成故障。约束必须是机械可检的。

// consoleSpawnAllowMarker 是"有意不隐藏"的注释标记。
const consoleSpawnAllowMarker = "不隐藏："

// skipFiles 是不参与扫描的文件（相对仓库根）：本包的两个构造函数就是"隐藏"的实现本身。
var skipFiles = map[string]bool{
	"internal/proc/proc.go": true,
}

// skipDirNames 是遍历时跳过的目录名。
var skipDirNames = map[string]bool{
	".git": true, "bin": true, "node_modules": true, "tools": true, "runtime": true,
}

var (
	execCallRx = regexp.MustCompile(`exec\.Command(Context)?\(`)
	hiddenRx   = regexp.MustCompile(`proc\.Hide\(|proc\.Command(Context)?\(|hideWindow\(`)
)

// TestConsoleSpawnsAreHidden 扫描启动器与 gm 模块的 Go 源码，检查每个子进程调用点。
func TestConsoleSpawnsAreHidden(t *testing.T) {
	// 测试的工作目录是 internal/proc，仓库根往上两级。
	repoRoot, err := filepath.Abs(filepath.Join("..", ".."))
	if err != nil {
		t.Fatal(err)
	}
	roots := []string{
		filepath.Join(repoRoot, "internal"),
		filepath.Join(repoRoot, "cmd"),
		filepath.Join(repoRoot, "gm"), // 独立模块，另有自己的 hideWindow 辅助
	}

	checked, violations := 0, 0
	for _, root := range roots {
		err := filepath.WalkDir(root, func(p string, d os.DirEntry, err error) error {
			if err != nil {
				if os.IsNotExist(err) {
					return nil
				}
				return err
			}
			if d.IsDir() {
				if skipDirNames[d.Name()] {
					return filepath.SkipDir
				}
				return nil
			}
			if !strings.HasSuffix(d.Name(), ".go") || strings.HasSuffix(d.Name(), "_test.go") {
				return nil
			}
			rel, relErr := filepath.Rel(repoRoot, p)
			if relErr != nil {
				return relErr
			}
			rel = filepath.ToSlash(rel)
			if skipFiles[rel] {
				return nil
			}
			data, readErr := os.ReadFile(p)
			if readErr != nil {
				return readErr
			}
			lines := strings.Split(string(data), "\n")
			for i, line := range lines {
				if !execCallRx.MatchString(line) {
					continue
				}
				checked++
				// 判定窗口：本行 + 上两行 + 下两行（同一条语句常被拆成多行）。
				lo := i - 2
				if lo < 0 {
					lo = 0
				}
				hi := i + 2
				if hi > len(lines)-1 {
					hi = len(lines) - 1
				}
				window := strings.Join(lines[lo:hi+1], "\n")
				if hiddenRx.MatchString(window) || strings.Contains(window, consoleSpawnAllowMarker) {
					continue
				}
				violations++
				t.Errorf("%s:%d 用裸 exec 拉起子进程，但没有隐藏窗口：\n\t%s\n"+
					"  请改用 proc.Command / proc.CommandContext（或包一层 proc.Hide）；\n"+
					"  若目标确实是 GUI 程序（不分配控制台），请紧邻一行加注释「%s<原因>」。",
					rel, i+1, strings.TrimSpace(line), consoleSpawnAllowMarker)
			}
			return nil
		})
		if err != nil {
			t.Fatalf("遍历 %s 失败：%v", root, err)
		}
	}
	if checked == 0 {
		t.Fatal("没有扫描到任何 exec.Command 调用点：扫描路径或正则失效了")
	}
	t.Logf("已检查 %d 个子进程调用点，违规 %d 处", checked, violations)
}

// 构造器本身必须带上隐藏窗口属性（CreateNoWindow + HideWindow）。
func TestCommandHelpersHideWindow(t *testing.T) {
	c1 := Command("cmd", "/c", "echo", "hi")
	if c1.SysProcAttr == nil || !c1.SysProcAttr.HideWindow {
		t.Error("proc.Command 必须设置 HideWindow")
	}
	if c1.SysProcAttr.CreationFlags&createNoWindow == 0 {
		t.Error("proc.Command 必须带 CREATE_NO_WINDOW")
	}
	c2 := CommandContext(context.Background(), "cmd", "/c", "echo", "hi")
	if c2.SysProcAttr == nil || !c2.SysProcAttr.HideWindow || c2.SysProcAttr.CreationFlags&createNoWindow == 0 {
		t.Error("proc.CommandContext 必须带上隐藏窗口属性")
	}
	c3 := Hide(exec.Command("cmd"))
	if c3 == nil || c3.SysProcAttr == nil || c3.SysProcAttr.CreationFlags&createNoWindow == 0 {
		t.Error("proc.Hide 必须给任意命令补上隐藏窗口属性")
	}
	if Hide(nil) != nil {
		t.Error("Hide(nil) 应当原样返回 nil，不应 panic")
	}
}
