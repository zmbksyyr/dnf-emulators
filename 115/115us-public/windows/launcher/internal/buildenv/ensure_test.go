package buildenv

import (
	"bytes"
	"context"
	"errors"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"dfolauncher/internal/logbus"
	"dfolauncher/internal/toolchain"
)

// fetchCall 是一次"按清单取包"的调用记录。
type fetchCall struct {
	names []string
	force bool
}

// fetchRecorder 是 fetch 的替身：记录调用、按需制造"装好了/装不上/清单里没有"三种结局，
// **绝不联网**。apply 用来模拟"解压到位"的副作用（写出对应的文件/目录）。
type fetchRecorder struct {
	calls   []fetchCall
	outcome toolchain.Outcome
	errs    []error // 按调用次序取；用尽后按 err 字段
	err     error
	apply   func(root string, names []string, force bool)
}

func (r *fetchRecorder) hook() func(context.Context, string, []string, bool, *logbus.Bus, func(string, int64, int64)) (toolchain.Outcome, error) {
	return func(_ context.Context, root string, names []string, force bool, _ *logbus.Bus, _ func(string, int64, int64)) (toolchain.Outcome, error) {
		r.calls = append(r.calls, fetchCall{names: append([]string(nil), names...), force: force})
		if r.apply != nil {
			r.apply(root, names, force)
		}
		out := r.outcome
		out.Installed = true
		err := r.err
		if len(r.errs) >= len(r.calls) {
			err = r.errs[len(r.calls)-1]
		}
		return out, err
	}
}

// swapFetch 安装替身并在测试结束时还原（默认实现是真实源链，测试里绝不能被调用到网络上）。
func swapFetch(t *testing.T, rec *fetchRecorder) {
	t.Helper()
	old := fetch
	fetch = rec.hook()
	t.Cleanup(func() { fetch = old })
}

// swapRunGo 安装编译器替身：用来证明"准备编译环境这条路上一次编译器都没被调用"。
// 返回调用次数指针。
func swapRunGo(t *testing.T) *int {
	t.Helper()
	calls := 0
	old := runGo
	runGo = func(context.Context, string, *logbus.Bus, *bytes.Buffer, ...string) error {
		calls++
		return errors.New("准备编译环境这条路上不该调用编译器")
	}
	t.Cleanup(func() { runGo = old })
	return &calls
}

// TestEnsureNeverCallsCompiler：Ensure（准备编译环境）**只走源链**，一次编译器都不许调用。
//
// 这是"默认绝不编译"的边界：下载预编译包与调编译器是两件事，插进来的任何一次编译都意味着
// 玩家会在没同意的情况下等上几分钟、并多占几 GB 构建缓存。
func TestEnsureNeverCallsCompiler(t *testing.T) {
	root := t.TempDir()
	t.Setenv("DFO_TOOLS", "")
	mkfile(t, filepath.Join(ModuleDir(root), "go.mod"), "module dfolan\n") // 源码已在：只缺 go 与依赖缓存
	compiler := swapRunGo(t)

	rec := &fetchRecorder{apply: func(root string, names []string, _ bool) {
		for _, n := range names {
			switch n {
			case GoPackage:
				mkfile(t, GoExePath(root), "stub-go")
			case GopathPackage:
				if err := os.MkdirAll(ModCacheDir(root), 0o755); err != nil {
					t.Error(err)
				}
			case SourcePackage:
				mkfile(t, filepath.Join(ModuleDir(root), "go.mod"), "module dfolan\n")
			}
		}
	}}
	swapFetch(t, rec)

	ready, installed, err := Ensure(context.Background(), root, logbus.New(50), nil)
	if err != nil {
		t.Fatalf("准备编译环境失败：%v", err)
	}
	if !ready || !installed {
		t.Fatalf("应当取回缺的包并报告就绪：ready=%v installed=%v", ready, installed)
	}
	if *compiler != 0 {
		t.Fatalf("准备编译环境时调用了编译器 %d 次", *compiler)
	}
	if len(rec.calls) != 1 {
		t.Fatalf("应当只取一轮，实际 %d 轮：%+v", len(rec.calls), rec.calls)
	}
	// 只点名缺的两个包（源码已经在盘上，不该重下 10 MB，更不该重下 208 MB 的工具链）。
	if got := strings.Join(rec.calls[0].names, ","); got != GoPackage+","+GopathPackage {
		t.Errorf("点名的包 = %q，期望 %q", got, GoPackage+","+GopathPackage)
	}
	if rec.calls[0].force {
		t.Error("第一轮不该是强制重下")
	}
}

// TestEnsureForcesRefetchWhenCheckLies：清单的 check 只认单个文件，会被"包被跳过"骗过去。
//
// 现场形态：tools/go/bin/go.exe 在盘上（check 命中 → 整包跳过下载），但 tools/gopath 被删了。
// 复核必然继续失败，此时唯一有效的动作是把**仍然缺的包**强制重取一次。
func TestEnsureForcesRefetchWhenCheckLies(t *testing.T) {
	root := t.TempDir()
	t.Setenv("DFO_TOOLS", "")
	mkfile(t, GoExePath(root), "stub-go")                                  // check 命中
	mkfile(t, filepath.Join(ModuleDir(root), "go.mod"), "module dfolan\n") // 源码也在
	swapRunGo(t)

	rec := &fetchRecorder{apply: func(root string, names []string, force bool) {
		// 第一轮什么都不做（模拟"check 命中 → 整包跳过"），强制那一轮才真装上。
		if !force {
			return
		}
		for _, n := range names {
			if n == GopathPackage {
				if err := os.MkdirAll(ModCacheDir(root), 0o755); err != nil {
					t.Error(err)
				}
			}
		}
	}}
	swapFetch(t, rec)

	ready, _, err := Ensure(context.Background(), root, logbus.New(50), nil)
	if err != nil {
		t.Fatalf("强制重取后应当就绪：%v", err)
	}
	if !ready {
		t.Fatal("强制重取后应当就绪")
	}
	if len(rec.calls) != 2 {
		t.Fatalf("应当「复核失败 → 强制重取」一轮，实际 %d 轮：%+v", len(rec.calls), rec.calls)
	}
	if rec.calls[0].force {
		t.Error("第一轮不该强制")
	}
	if !rec.calls[1].force {
		t.Error("第二轮必须强制（忽略 check 探测）")
	}
	// 第二轮只重取仍然缺的那一个包 —— 不能因为 gopath 缺就把 208 MB 的工具链再下一遍。
	if got := strings.Join(rec.calls[1].names, ","); got != GopathPackage {
		t.Errorf("第二轮点名 = %q，期望只重取 %q", got, GopathPackage)
	}
}

// TestEnsureNoPointlessRetryWhenPackageAbsent：清单里根本没有这个包时**不许**白等第二轮 ——
// 那份清单再下一遍也还是没有（"源太旧"是内容性结论，不是网络问题）。
func TestEnsureNoPointlessRetryWhenPackageAbsent(t *testing.T) {
	root := t.TempDir()
	t.Setenv("DFO_TOOLS", "")
	swapRunGo(t)

	rec := &fetchRecorder{
		outcome: toolchain.Outcome{AbsentNames: []string{GoPackage, GopathPackage, SourcePackage}},
		err:     toolchain.ErrPackageNotInManifest,
	}
	swapFetch(t, rec)

	ready, _, err := Ensure(context.Background(), root, logbus.New(50), nil)
	if err == nil {
		t.Fatal("清单里没有包时必须报错")
	}
	if ready {
		t.Fatal("没取到包时不该报告就绪")
	}
	if len(rec.calls) != 1 {
		t.Fatalf("清单缺包不该重试，实际 %d 轮", len(rec.calls))
	}
	// 报错必须是可执行的中文：原因 + 缺什么 + 该放哪儿 + 下一步 + "不会编译"。
	for _, want := range []string{
		"依赖清单里没有",
		"还缺什么",
		"Go 工具链应放在",
		"依赖缓存应放在",
		"服务端源码应放在",
		"下一步",
		"不会在本机编译",
		GoExePath(root),
		ModCacheDir(root),
		ModuleDir(root),
	} {
		if !strings.Contains(err.Error(), want) {
			t.Errorf("报错里缺少 %q：\n%s", want, err.Error())
		}
	}
}

// TestEnsureZeroCostWhenReady：已经齐备时**零下载**：替身一次都不该被调用。
func TestEnsureZeroCostWhenReady(t *testing.T) {
	root := t.TempDir()
	t.Setenv("DFO_TOOLS", "")
	mkfile(t, GoExePath(root), "stub-go")
	if err := os.MkdirAll(ModCacheDir(root), 0o755); err != nil {
		t.Fatal(err)
	}
	mkfile(t, filepath.Join(ModuleDir(root), "go.mod"), "module dfolan\n")
	compiler := swapRunGo(t)
	rec := &fetchRecorder{apply: func(string, []string, bool) { t.Error("齐备时不该取包") }}
	swapFetch(t, rec)

	ready, installed, err := Ensure(context.Background(), root, logbus.New(50), nil)
	if err != nil {
		t.Fatal(err)
	}
	if !ready || installed {
		t.Fatalf("齐备时应 ready=true installed=false，实际 %v/%v", ready, installed)
	}
	if len(rec.calls) != 0 {
		t.Fatalf("齐备时不该发任何取包请求，实际 %d 次", len(rec.calls))
	}
	if *compiler != 0 {
		t.Fatal("齐备时也不该发生编译")
	}
}

// TestEnsureRejectsEmptyRoot：没有整合包目录时直接报错，不去猜路径。
func TestEnsureRejectsEmptyRoot(t *testing.T) {
	rec := &fetchRecorder{}
	swapFetch(t, rec)
	ready, installed, err := Ensure(context.Background(), "", nil, nil)
	if err == nil || ready || installed {
		t.Fatalf("空 root 应报错且不取任何包：ready=%v installed=%v err=%v", ready, installed, err)
	}
	if len(rec.calls) != 0 {
		t.Fatal("空 root 不该发起取包")
	}
}

// TestFetchReasonClassifies：取包失败的三类原因必须分开说（下一步不一样）。
func TestFetchReasonClassifies(t *testing.T) {
	for _, item := range []struct {
		err  error
		want string
	}{
		{toolchain.ErrPackageNotInManifest, "依赖清单里没有"},
		{context.DeadlineExceeded, "下载超时"},
		{errors.New("sha256 校验失败：哈希不符"), "sha256 校验失败"},
		{errors.New("dial tcp 1.2.3.4:443: connect: connection refused"), "connection refused"},
	} {
		if got := fetchReason(item.err); !strings.Contains(got, item.want) {
			t.Errorf("fetchReason(%v) = %q，应含 %q", item.err, got, item.want)
		}
	}
	if got := fetchReason(nil); got != "" {
		t.Errorf("没有错误时不该造原因，得到 %q", got)
	}
}
