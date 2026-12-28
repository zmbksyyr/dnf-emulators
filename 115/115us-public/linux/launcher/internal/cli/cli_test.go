package cli

import "testing"

// Guards the decision that could break the interface: taking over an invocation that was
// meant for the GUI. Every interface-only form is pinned here.
func TestParse(t *testing.T) {
	cases := []struct {
		name        string
		args        []string
		handled     bool
		checkOnly   bool
		sourceBuild bool
		mode        string
		buildServer string
	}{
		{"no arguments starts the interface", nil, false, false, false, "", ""},
		{"an unknown flag stays with the interface", []string{"--gm-window"}, false, false, false, "", ""},
		{"another unknown flag declines too", []string{"--not-ours"}, false, false, false, "", ""},
		{"a flag mixed with an unknown one declines", []string{"--check", "--gm-window"}, false, false, false, "", ""},
		{"check", []string{"--check"}, true, true, false, "", ""},
		{"source build plus server only", []string{"--source-build", "--server-only"}, true, false, true, "server-only", ""},
		{"client only is not a launcher CLI mode (stays with the interface)", []string{"--client-only"}, false, false, false, "", ""},
		{"launch", []string{"--launch"}, true, false, false, "interactive", ""},
		{"interactive", []string{"--interactive"}, true, false, false, "interactive", ""},
		{"help", []string{"--help"}, true, false, false, "", ""},
		// 存储档位开关（--storage-route）随「彻底移除 pgsql 支持」删除：只认内置 SQLite，
		// 没有第二条档位可切，于是它现在只是一个"认不出来"的开关 —— 整条命令行交回图形界面。
		{"the removed storage route flag declines", []string{"--storage-route", "sqlite"}, false, false, false, "", ""},
		{"the removed storage route flag declines with an equals sign", []string{"--storage-route=sqlite"}, false, false, false, "", ""},
		// 从源码编译（2026-10-05）：裸开关 = build；带取值只认 `=` 写法（不吃下一个参数）。
		{"build server defaults to build", []string{"--build-server"}, true, false, false, "", "build"},
		{"build server stage ensure", []string{"--build-server=ensure"}, true, false, false, "", "ensure"},
		{"build server stage estimate", []string{"--build-server=estimate"}, true, false, false, "", "estimate"},
		{"an unknown stage reaches the CLI (which reports it)", []string{"--build-server=compile"}, true, false, false, "", "compile"},
		{"an empty stage declines", []string{"--build-server="}, false, false, false, "", ""},
		{"build server does not swallow the next argument", []string{"--build-server", "--check"}, true, true, false, "", "build"},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			got := Parse(tc.args)
			if got.Handled != tc.handled {
				t.Fatalf("Handled = %v, want %v", got.Handled, tc.handled)
			}
			if !tc.handled {
				return
			}
			if got.CheckOnly != tc.checkOnly || got.SourceBuild != tc.sourceBuild || got.Mode != tc.mode {
				t.Errorf("parsed %+v, want checkOnly=%v sourceBuild=%v mode=%q",
					got, tc.checkOnly, tc.sourceBuild, tc.mode)
			}
			if got.BuildServer != tc.buildServer {
				t.Errorf("BuildServer = %q, want %q", got.BuildServer, tc.buildServer)
			}
		})
	}
}

// TestParseRoot 钉住包根的显式覆盖（2026-10-05 业主决策后唯一的"指定目录"入口）：
// `--root <path>` 与 `--root=<path>` 都认，只记取值**不**把命令行变成 CLI 动作
// （光给一个 --root 仍要打开界面，否则有人只写一个 --root 就会把游戏拉起来）。
func TestParseRoot(t *testing.T) {
	cases := []struct {
		name  string
		args  []string
		root  string
		wantH bool
	}{
		{"root alone still opens the interface", []string{"--root", `D:\115us`}, `D:\115us`, false},
		{"root with an equals sign", []string{`--root=D:\115us`, "--check"}, `D:\115us`, true},
		{"root with a separate value", []string{"--root", `D:\115us`, "--check"}, `D:\115us`, true},
		{"root does not swallow a flag", []string{"--root", "--check"}, "", false},
		{"a root without a value declines", []string{"--root"}, "", false},
		{"an empty root declines", []string{"--root="}, "", false},
		{"no root at all", []string{"--check"}, "", true},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			got := Parse(tc.args)
			if got.Root != tc.root {
				t.Fatalf("Root = %q, want %q", got.Root, tc.root)
			}
			if got.Handled != tc.wantH {
				t.Fatalf("Handled = %v, want %v", got.Handled, tc.wantH)
			}
			// RootFlag 是 cmd/launcher 在 Parse 之前用的同一个口径：取值必须一致。
			if value, ok := RootFlag(tc.args); ok != (tc.root != "") || value != tc.root {
				t.Fatalf("RootFlag = (%q, %v)，want (%q, %v)", value, ok, tc.root, tc.root != "")
			}
		})
	}
}
