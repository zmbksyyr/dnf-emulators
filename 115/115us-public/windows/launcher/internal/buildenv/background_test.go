package buildenv

// 「取编译环境」这条路与「开始游戏能不能点」之间的关系（业主 2026-10-06 追加要求）。
//
// 现场：点「强制编译服务端」时缺编译环境，整屏弹「正在准备游戏环境…」遮罩 + 下载 141 MB，
// 玩家既不能开始游戏、也不能继续玩。业主原话：「下载改为后台下载，不要弹窗占着，
// 大家可以一边玩一边下」。
//
// 所以这两条必须成立，而且都要有测试钉住：
//  1. 下载编译环境的这段时间里，**就绪判据不能变成"忙"** —— 那个 busy（prebuilt.DefaultStatus）
//     正是界面把「开始游戏」置灰的依据（见 cmd/launcher/prebuilt.go 的 readinessSnapshot）。
//  2. 这条路上一个字节都不许碰 prebuilt 的那份忙标志（源码级），免得日后有人图省事
//     拿 prebuilt.Ensure 来干这活，把"后台下载"又变回"挡住玩家"。

import (
	"context"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"

	"dfolauncher/internal/logbus"
	"dfolauncher/internal/prebuilt"
	"dfolauncher/internal/toolchain"
)

// TestEnsureKeepsStartReadinessUnbusy：下载编译环境的**全过程**里，
// 「开始游戏」的就绪判据都必须是"不忙"（否则玩家点不了开始游戏，正是业主投诉的那件事）。
func TestEnsureKeepsStartReadinessUnbusy(t *testing.T) {
	if busy, detail := prebuilt.DefaultStatus.Snapshot(); busy {
		t.Fatalf("前置条件不成立：补预编译程序的忙标志一开始就该是空闲的（实际 %v %q）", busy, detail)
	}
	root := t.TempDir()
	t.Setenv("DFO_TOOLS", "")
	swapRunGo(t) // 这条路永远不编译

	progressSeen := 0
	// 与生产接线一致：Ensure 的进度回调就是 cmd/launcher 的 compileEnvProgress（非模态出口）。
	progress := func(name string, done, total int64) {
		progressSeen++
		// 进度回调被调用的这一刻 = "正在下载"：此时查一次就绪判据，也就是玩家此刻点
		// 「开始游戏」时界面会读到的那份状态。
		if busy, detail := prebuilt.DefaultStatus.Snapshot(); busy {
			t.Errorf("下载 %s（%d/%d 字节）期间 prebuilt.DefaultStatus 变成了忙（%q）："+
				"界面会把「开始游戏」置灰 —— 后台下载不该拦玩家", name, done, total, detail)
		}
	}
	old := fetch
	fetch = func(_ context.Context, root string, names []string, _ bool, _ *logbus.Bus,
		gotProgress func(name string, done, total int64)) (toolchain.Outcome, error) {
		// 模拟"正在下载"：按包推一次进度（与 toolchain 的整包/分片口径一致：done/total 是整包字节）。
		for _, n := range names {
			if gotProgress != nil {
				gotProgress(n, 16<<20, 64<<20)
			}
		}
		// 真把包装上（替身，绝不联网）。
		for _, n := range names {
			switch n {
			case GoPackage:
				mkfile(t, GoExePath(root), "stub-go")
			case GopathPackage:
				if err := os.MkdirAll(ModCacheDir(root), 0o755); err != nil {
					t.Fatal(err)
				}
			case SourcePackage:
				mkfile(t, filepath.Join(ModuleDir(root), "go.mod"), "module dfolan\n")
			}
		}
		return toolchain.Outcome{Installed: true}, nil
	}
	t.Cleanup(func() { fetch = old })

	ready, installed, err := Ensure(context.Background(), root, logbus.New(50), progress)
	if err != nil {
		t.Fatalf("准备编译环境失败：%v", err)
	}
	if !ready || !installed {
		t.Fatalf("应当取回缺的包并报告就绪：ready=%v installed=%v", ready, installed)
	}
	if progressSeen == 0 {
		t.Fatal("替身一次进度都没推：这条测试什么也没验证到")
	}
	if busy, detail := prebuilt.DefaultStatus.Snapshot(); busy {
		t.Fatalf("整轮下载结束后 prebuilt.DefaultStatus 仍是忙（%q）", detail)
	}
}

// TestCompileEnvSourcesNeverTouchPrebuiltBusyFlag：源码级守门 ——
// 编译环境的取包/解压这条路（本包）不许引用 prebuilt 的忙标志。
//
// 为什么是源码级断言：那个 busy 只影响界面按钮，行为测试只能钉住"当前实现没设置它"，
// 挡不住日后有人 import 进来直接 Begin/End。判据的口径与 buildenv/guard_test.go 一致。
func TestCompileEnvSourcesNeverTouchPrebuiltBusyFlag(t *testing.T) {
	_, thisFile, _, ok := runtime.Caller(0)
	if !ok {
		t.Fatal("拿不到测试文件路径")
	}
	dir := filepath.Dir(thisFile)
	for _, name := range []string{"buildenv.go", "ensure.go", "decide.go", "ipc.go", "build.go"} {
		body, err := os.ReadFile(filepath.Join(dir, name))
		if err != nil {
			t.Fatalf("读 %s 失败：%v", name, err)
		}
		text := string(body)
		for _, bad := range []string{"DefaultStatus", `"dfolauncher/internal/prebuilt"`} {
			if strings.Contains(text, bad) {
				t.Errorf("%s 里出现 %q：取编译环境这条路不许碰 prebuilt 的忙标志"+
					"（那会把「开始游戏」置灰，业主 2026-10-06 明确要求下载期间可以照常游戏）", name, bad)
			}
		}
	}
}
