package buildenv

import (
	"context"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"dfolauncher/internal/logbus"

	"golang.org/x/sys/windows"
)

// 替身 go.exe 的三个环境变量。
//
// 为什么这样造替身（而不是塞一个 .bat）：编译是**直接 CreateProcess 一个 exe**，测试里不能起
// 真编译器、也不该依赖任何外部程序。最省事又最接近真实形态的做法是让**测试二进制自己**充当它：
// 把它复制到 tools/go/bin/go.exe，带上 fakeGoEnv 再被启动时，TestMain 在测试框架之前接管进程，
// 按 argv 写出目标文件、把 argv 记进日志。
const (
	fakeGoEnv     = "DFOL_BUILDENV_FAKE_GO"
	fakeGoLogEnv  = "DFOL_BUILDENV_FAKE_GO_LOG"
	fakeGoFailEnv = "DFOL_BUILDENV_FAKE_GO_FAIL"
	// fakeGoFailOnceEnv 指向一个"失败一次"的标记文件：第一次编译失败时写下它，之后就放行。
	// 用它来测**编译失败 → 自修复 → 自动重编一次**这条链（见 selfheal_test.go）。
	fakeGoFailOnceEnv = "DFOL_BUILDENV_FAKE_GO_FAIL_ONCE"
	// fakeGoSayEnv 是要额外打到 stderr 的文本（`\n` 会被还原成换行）。
	// 用它喂出"形如 go 的重复定义报错"，自修复才认得出哪份文件该退场。
	fakeGoSayEnv = "DFOL_BUILDENV_FAKE_GO_SAY"
)

// TestMain：带 fakeGoEnv 启动 = 扮演替身编译器；否则正常跑测试。
func TestMain(m *testing.M) {
	if os.Getenv(fakeGoEnv) != "" {
		os.Exit(fakeGoMain())
	}
	os.Exit(m.Run())
}

// fakeGoMain 是替身 go.exe 的全部行为：记录 argv 与工作目录 → （可选）模拟失败 →
// 写构建缓存 → 写出目标文件。
//
// 记录格式（用制表符分隔，路径里带空格也不会串位）：cwd\t<工作目录>\t<argv...>
func fakeGoMain() int {
	args := os.Args[1:]
	if p := os.Getenv(fakeGoLogEnv); p != "" {
		if f, err := os.OpenFile(p, os.O_CREATE|os.O_WRONLY|os.O_APPEND, 0o644); err == nil {
			cwd, _ := os.Getwd()
			_, _ = fmt.Fprintf(f, "cwd\t%s\t%s\n", cwd, strings.Join(args, " "))
			_ = f.Close()
		}
	}
	pkg, out := "", ""
	for i := 0; i < len(args); i++ {
		switch {
		case args[i] == "-o" && i+1 < len(args):
			out = args[i+1]
			i++
		case strings.HasPrefix(args[i], "./cmd/"):
			pkg = args[i]
		}
	}
	if pkg == "" || out == "" {
		fmt.Fprintf(os.Stderr, "fake go: 参数不认识：%v\n", args)
		return 2
	}
	// 模拟构建缓存：写进 GOCACHE（由 serverbuild.BuildEnv 指到包内 tools/gopath/gocache），
	// 否则"编译后清理 GOCACHE"没有东西可清、也就断言不出清理真的发生了。
	// 刻意放在"模拟失败"之前：真实的 go 也是边编边写缓存，最后才因某个包失败而报错。
	if cache := os.Getenv("GOCACHE"); cache != "" {
		dir := filepath.Join(cache, "fake")
		if err := os.MkdirAll(dir, 0o755); err == nil {
			name := strings.NewReplacer("/", "_", "\\", "_").Replace(pkg)
			_ = os.WriteFile(filepath.Join(dir, name), make([]byte, 4096), 0o644)
		}
	}
	if fail := os.Getenv(fakeGoFailEnv); fail != "" && strings.Contains(pkg, fail) {
		once := os.Getenv(fakeGoFailOnceEnv)
		if once == "" || !fileExistsAt(once) {
			if once != "" {
				_ = os.WriteFile(once, []byte("failed\n"), 0o644)
			}
			if say := os.Getenv(fakeGoSayEnv); say != "" {
				fmt.Fprintln(os.Stderr, strings.ReplaceAll(say, `\n`, "\n"))
			}
			fmt.Fprintf(os.Stderr, "fake go: 模拟编译失败：%s\n", pkg)
			return 1
		}
	}
	if err := os.MkdirAll(filepath.Dir(out), 0o755); err != nil {
		fmt.Fprintf(os.Stderr, "fake go: 建目录失败：%v\n", err)
		return 1
	}
	if err := os.WriteFile(out, []byte("fake build of "+pkg), 0o755); err != nil {
		fmt.Fprintf(os.Stderr, "fake go: 写产物失败：%v\n", err)
		return 1
	}
	fmt.Printf("fake go: 已写出 %s\n", out)
	return 0
}

// fakeCompilerRoot 造一个"编译环境齐备"的临时整合包：源码（go.mod + 两个命令）+ 依赖缓存 +
// 替身 Go 工具链。两个命令目录必须建：Build 会先检查它们（缺了就直接报错，不启动编译器）。
func fakeCompilerRoot(t *testing.T) string {
	t.Helper()
	t.Setenv("DFO_TOOLS", "")
	root := t.TempDir()
	mkfile(t, filepath.Join(ModuleDir(root), "go.mod"), "module dfolan\n\ngo 1.26.0\n")
	mkfile(t, filepath.Join(ModuleDir(root), "cmd", "wireprobe", "main.go"), "package main\n")
	mkfile(t, filepath.Join(ModuleDir(root), "cmd", "dfolauncher", "main.go"), "package main\n")
	mkfile(t, filepath.Join(GopathDir(root), "pkg", "mod", "example.com", "dep@v1.0.0", "dep.go"), "package dep\n")

	// 把测试二进制复制成 tools/go/bin/go.exe。
	self, err := os.Executable()
	if err != nil {
		t.Skipf("拿不到测试程序自身的路径，跳过替身编译：%v", err)
	}
	data, err := os.ReadFile(self)
	if err != nil {
		t.Skipf("读不到测试程序自身，跳过替身编译：%v", err)
	}
	exe := GoExePath(root)
	if err := os.MkdirAll(filepath.Dir(exe), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(exe, data, 0o755); err != nil {
		t.Fatal(err)
	}
	t.Setenv(fakeGoEnv, "1")
	t.Setenv(fakeGoLogEnv, filepath.Join(t.TempDir(), "argv.log"))
	return root
}

// TestBuildCompilesBothTargetsAndCleansOnlyBuildCache：用替身编译器证明"从源码编译"这条路的
// 全部可观察行为：argv 形状、两个目标都编、产物落点、GOCACHE 被清、模块缓存被留下。
func TestBuildCompilesBothTargetsAndCleansOnlyBuildCache(t *testing.T) {
	root := fakeCompilerRoot(t)
	log := logbus.New(500)
	defer log.Close()

	res, err := Build(context.Background(), root, log)
	if err != nil {
		t.Fatalf("替身编译失败：%v", err)
	}

	// 两次编译调用：先服务端程序、再编排 CLI。
	lines := readLines(t, os.Getenv(fakeGoLogEnv))
	if len(lines) != 2 {
		t.Fatalf("应当有两次编译调用（服务端程序 + 编排 CLI），实际 %d 次：%v", len(lines), lines)
	}
	// 每条记录都是 cwd\t<工作目录>\t<argv...>。
	cwd0, argv0 := splitFakeLog(t, lines[0])
	cwd1, argv1 := splitFakeLog(t, lines[1])
	// 工作目录必须是服务端模块根，否则 go 找不到 go.mod（在启动器进程的当前目录里编是编不出来的）。
	if !strings.EqualFold(filepath.Clean(cwd0), filepath.Clean(ModuleDir(root))) {
		t.Errorf("编译工作目录 = %q，期望 %q", cwd0, ModuleDir(root))
	}
	if !strings.EqualFold(filepath.Clean(cwd1), filepath.Clean(ModuleDir(root))) {
		t.Errorf("编排 CLI 的编译工作目录 = %q，期望 %q", cwd1, ModuleDir(root))
	}
	// argv 形状：build -trimpath -o <目标> <包路径>。
	for _, want := range []string{"build", "-trimpath", "./cmd/wireprobe", "-o " + CandidateExePath(root)} {
		if !strings.Contains(argv0, want) {
			t.Errorf("服务端程序的 argv 缺少 %q：%s", want, argv0)
		}
	}
	for _, want := range []string{"build", "-trimpath", "./cmd/dfolauncher", "-o " + CLIExePath(root)} {
		if !strings.Contains(argv1, want) {
			t.Errorf("编排 CLI 的 argv 缺少 %q：%s", want, argv1)
		}
	}

	// 两个产物都必须真的在盘上：服务端程序被显式发布成 PVF 直读默认程序。
	if got := readFile(t, ServerExePath(root)); got != "fake build of ./cmd/wireprobe" {
		t.Errorf("服务端程序内容 = %q", got)
	}
	if got := readFile(t, CLIExePath(root)); got != "fake build of ./cmd/dfolauncher" {
		t.Errorf("编排 CLI 内容 = %q", got)
	}
	if res.ServerBytes <= 0 || res.CLIBytes <= 0 {
		t.Errorf("产物大小必须报出来：%d / %d", res.ServerBytes, res.CLIBytes)
	}
	if res.ElapsedMS < 0 || res.ServerExe != ServerExePath(root) || res.CLIExe != CLIExePath(root) {
		t.Errorf("结果结构不对：%+v", res)
	}
	if res.CandidateExe != CandidateExePath(root) {
		t.Errorf("候选版落点 = %q，期望 %q", res.CandidateExe, CandidateExePath(root))
	}

	// 构建缓存必须被清掉（只有它可清）。
	if _, err := os.Stat(filepath.Join(GopathDir(root), "gocache")); !os.IsNotExist(err) {
		t.Errorf("编译后的构建缓存应被清理，stat err=%v", err)
	}
	if res.CacheFreedBytes <= 0 {
		t.Errorf("清理释放量应当 > 0，实际 %d", res.CacheFreedBytes)
	}
	// 依赖缓存是"下次离线编译"的本钱，绝不能删。
	if _, err := os.Stat(filepath.Join(GopathDir(root), "pkg", "mod", "example.com", "dep@v1.0.0", "dep.go")); err != nil {
		t.Fatalf("模块缓存不能被清理掉：%v", err)
	}
}

// TestBuildReportsCompilerFailure：编不过时必须是非 0 结果 + 可读的中文错误，
// 并且把编译器自己说的话（[go] 开头的日志行）留在日志里。
func TestBuildReportsCompilerFailure(t *testing.T) {
	for _, item := range []struct {
		name    string
		failPkg string
		want    string
	}{
		{"服务端程序编不过", "./cmd/wireprobe", "编译服务端程序失败"},
		{"编排 CLI 编不过", "./cmd/dfolauncher", "编译服务端编排 CLI 失败"},
	} {
		t.Run(item.name, func(t *testing.T) {
			root := fakeCompilerRoot(t)
			t.Setenv(fakeGoFailEnv, item.failPkg)
			log := logbus.New(500)
			defer log.Close()

			_, err := Build(context.Background(), root, log)
			if err == nil {
				t.Fatal("编译器失败时必须报错")
			}
			if !strings.Contains(err.Error(), item.want) {
				t.Errorf("报错应点明失败的是哪一步（%q）：%v", item.want, err)
			}
			if !strings.Contains(err.Error(), "[go]") {
				t.Errorf("报错应指向编译器输出所在（[go] 日志行）：%v", err)
			}
			found := false
			for _, line := range log.Snapshot() {
				if strings.Contains(line.Text, "模拟编译失败") {
					found = true
				}
			}
			if !found {
				t.Error("编译器自己的报错应当进日志（否则玩家无从排查）")
			}
			// 失败也要把构建缓存收掉（"用后即清"）：替身每次被调用都会往 GOCACHE 里写 4 KB。
			if left := countFiles(filepath.Join(GopathDir(root), "gocache")); left != 0 {
				t.Errorf("编译失败后不该把构建缓存留在盘上，还剩 %d 个文件", left)
			}
		})
	}
}

// TestBuildRefusesWhenSourceLacksRequiredCommands：源码里缺命令目录时**提前**报错，不启动编译器。
//
// 2026-10-05 真机实测：发布仓库的 server-src 包（910 个文件）不含 cmd/dfolauncher ——
// 缺它时 go 只会说一句 "stat …\cmd\dfolauncher: directory not found"，玩家看不出是"包太旧"。
func TestBuildRefusesWhenSourceLacksRequiredCommands(t *testing.T) {
	for _, item := range []struct {
		name    string
		make    []string // 要建出来的命令目录
		want    string
		notWant string
	}{
		{"两个命令都没有", nil, "cmd/wireprobe", ""},
		{"只有服务端程序", []string{"cmd/wireprobe"}, "cmd/dfolauncher", "cmd/wireprobe（"},
	} {
		t.Run(item.name, func(t *testing.T) {
			root := fakeCompilerRoot(t)
			for _, dir := range []string{"cmd/wireprobe", "cmd/dfolauncher"} {
				_ = os.RemoveAll(filepath.Join(ModuleDir(root), filepath.FromSlash(dir)))
			}
			for _, dir := range item.make {
				mkfile(t, filepath.Join(ModuleDir(root), filepath.FromSlash(dir), "main.go"), "package main\n")
			}
			compiler := swapRunGo(t)

			_, err := Build(context.Background(), root, nil)
			if err == nil {
				t.Fatal("源码缺命令目录时必须报错")
			}
			for _, want := range []string{item.want, "server-src", ModuleDir(root)} {
				if !strings.Contains(err.Error(), want) {
					t.Errorf("报错里缺少 %q：%v", want, err)
				}
			}
			if item.notWant != "" && strings.Contains(err.Error(), item.notWant) {
				t.Errorf("不该把已经存在的命令也算成缺的（%q）：%v", item.notWant, err)
			}
			if *compiler != 0 {
				t.Fatal("源码都不全时不该启动编译器")
			}
		})
	}
}

// TestBuildRefusesWhenEnvironmentIncomplete：编译环境不齐时**明确报错**，绝不偷偷去下载 ——
// "下载"与"编译"必须在日志里是分开的两段。
func TestBuildRefusesWhenEnvironmentIncomplete(t *testing.T) {
	root := t.TempDir()
	t.Setenv("DFO_TOOLS", "")
	compiler := swapRunGo(t)
	rec := &fetchRecorder{apply: func(string, []string, bool) { t.Error("Build 不该自己取包") }}
	swapFetch(t, rec)

	_, err := Build(context.Background(), root, nil)
	if err == nil {
		t.Fatal("编译环境不齐时必须报错")
	}
	for _, want := range []string{"编译环境还没备齐", "Go 工具链", "准备编译环境", "不编译"} {
		if !strings.Contains(err.Error(), want) {
			t.Errorf("报错里缺少 %q：%v", want, err)
		}
	}
	if *compiler != 0 {
		t.Fatal("环境不齐时不该启动编译器")
	}
	if len(rec.calls) != 0 {
		t.Fatal("Build 不该自己下载（下载是 Ensure 的事）")
	}
}

// TestBuildRefusesWhenTargetInUse：目标程序正在跑时必须提前拦下来。
//
// Windows 上运行中的 exe **不允许覆盖写**（可以改名，不能写内容），而编译要跑几分钟；
// 不提前查的话玩家等完几分钟才看到 "Access is denied"，完全不知道是"游戏还开着"。
func TestBuildRefusesWhenTargetInUse(t *testing.T) {
	root := fakeCompilerRoot(t)
	target := ServerExePath(root)
	mkfile(t, target, "running-build")

	// 独占打开目标文件 = 模拟"这个程序正在被使用"（运行中的 exe 的映像节不允许写入）。
	path, err := windows.UTF16PtrFromString(target)
	if err != nil {
		t.Fatal(err)
	}
	h, err := windows.CreateFile(path, windows.GENERIC_READ, 0, nil, windows.OPEN_EXISTING, windows.FILE_ATTRIBUTE_NORMAL, 0)
	if err != nil {
		t.Skipf("无法以独占方式打开目标文件（%v），跳过", err)
	}
	defer windows.CloseHandle(h) //nolint:errcheck

	compiler := swapRunGo(t)
	if _, err := Build(context.Background(), root, nil); err == nil {
		t.Fatal("目标被占用时必须报错")
	} else {
		for _, want := range []string{"正在被占用", "停止游戏", target} {
			if !strings.Contains(err.Error(), want) {
				t.Errorf("报错里缺少 %q：%v", want, err)
			}
		}
	}
	if *compiler != 0 {
		t.Fatal("目标被占用时不该启动编译器")
	}
}

// fileExistsAt 报告路径上有一个普通文件（替身编译器判断"失败过一次"用的标记）。
func fileExistsAt(p string) bool {
	st, err := os.Stat(p)
	return err == nil && !st.IsDir()
}

// readLines 读替身编译器写的记录行。
func readLines(t *testing.T, path string) []string {
	t.Helper()
	data, err := os.ReadFile(path)
	if err != nil {
		t.Fatalf("读替身记录失败：%v", err)
	}
	var out []string
	for _, line := range strings.Split(string(data), "\n") {
		if line = strings.TrimSpace(line); line != "" {
			out = append(out, line)
		}
	}
	return out
}

func readFile(t *testing.T, path string) string {
	t.Helper()
	data, err := os.ReadFile(path)
	if err != nil {
		t.Fatalf("读 %s 失败：%v", path, err)
	}
	return string(data)
}

// splitFakeLog 拆开替身编译器写的记录：cwd\t<工作目录>\t<argv...>。
func splitFakeLog(t *testing.T, line string) (cwd, argv string) {
	t.Helper()
	parts := strings.SplitN(line, "\t", 3)
	if len(parts) != 3 || parts[0] != "cwd" {
		t.Fatalf("替身记录格式不对：%q", line)
	}
	return parts[1], parts[2]
}

// countFiles 数一个目录下的文件数（目录不存在算 0）。
func countFiles(dir string) int {
	n := 0
	_ = filepath.WalkDir(dir, func(_ string, d os.DirEntry, err error) error {
		if err == nil && !d.IsDir() {
			n++
		}
		return nil
	})
	return n
}
