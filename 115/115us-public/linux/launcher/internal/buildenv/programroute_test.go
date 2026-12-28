package buildenv

// 「源码同步完之后，把服务端程序弄到位该走哪条路」的单测（业主 2026-10-05/06 口径）。
//
// 判据以前写在 cmd/launcher/syncbuild.go 的 ensureServerProgram 里（if !compileEnvAvailable 那一段），
// 而那个包带一份要求提权的 rsrc.syso，测试二进制在普通权限下起不来 —— 于是"环境在不在 → 走哪条路"
// 这件事一直没有测试。判据挪到本包后，两种环境形态都能钉住。

import (
	"os"
	"testing"
)

// TestDecideProgramRoute 覆盖两种环境形态（业主盘上的是第二种）：
//
//	① 编译环境可物化 ⇒ 按源码编译。源码刚换新，只有按**同一份源码**编出来的程序才必然认识新配置；
//	② 可物化不了 ⇒ 按发布清单取回预编译程序（普通玩家零编译）。
//
// 注意 ② 之后仍然可能"新配置 + 旧程序"（2026-10-06 01:54 现场：发布方的预编译程序比配置旧）——
// 那由 ensureServerProgram 收尾时的 check.ProfileMismatch 复核 + 启动前同一条守卫兜住，
// 本判据只负责"这一轮该走哪条路"。
func TestDecideProgramRoute(t *testing.T) {
	t.Setenv("DFO_TOOLS", "")

	t.Run("编译环境可物化（tools/go + tools/gopath/pkg/mod 都在盘上）", func(t *testing.T) {
		root := t.TempDir()
		mkfile(t, GoExePath(root), "MZ")
		if err := os.MkdirAll(ModCacheDir(root), 0o755); err != nil {
			t.Fatal(err)
		}
		if got := DecideProgramRoute(root); got != RouteCompile {
			t.Fatalf("DecideProgramRoute = %v，want RouteCompile（能物化就必须按源码编译："+
				"源码刚换新，只有同一份源码编出来的程序才认识新配置）", got)
		}
	})

	t.Run("编译环境物化不了（普通玩家的整合包）", func(t *testing.T) {
		root := t.TempDir()
		if got := DecideProgramRoute(root); got != RoutePrebuilt {
			t.Fatalf("DecideProgramRoute = %v，want RoutePrebuilt（绝不编译）", got)
		}
	})

	t.Run("没有包根", func(t *testing.T) {
		if got := DecideProgramRoute(""); got != RoutePrebuilt {
			t.Fatalf("没有包根时应当是 RoutePrebuilt（不许出现「零条件通过」），得到 %v", got)
		}
	})
}

// TestProgramRouteMatchesCompileEnvAvailable 钉住"判据只有一处"：
// 路由与 compileEnvAvailable 必须对同一个包根给出同一个答案（否则会出现
// "判据说能编、走的路却去取预编译程序"这种自相矛盾）。
func TestProgramRouteMatchesCompileEnvAvailable(t *testing.T) {
	t.Setenv("DFO_TOOLS", "")
	cases := []struct {
		name    string
		goExe   bool
		modCach bool
	}{
		{"两件都在", true, true},
		{"只有 Go", true, false},
		{"只有依赖缓存", false, true},
		{"两件都没有", false, false},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			root := t.TempDir()
			if c.goExe {
				mkfile(t, GoExePath(root), "MZ")
			}
			if c.modCach {
				if err := os.MkdirAll(ModCacheDir(root), 0o755); err != nil {
					t.Fatal(err)
				}
			}
			available := CompileEnvAvailable(root)
			want := RoutePrebuilt
			if available {
				want = RouteCompile
			}
			if got := DecideProgramRoute(root); got != want {
				t.Fatalf("CompileEnvAvailable=%v 时 DecideProgramRoute=%v，want %v", available, got, want)
			}
		})
	}
}
