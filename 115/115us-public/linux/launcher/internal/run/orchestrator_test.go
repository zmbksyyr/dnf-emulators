package run

import (
	"bytes"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"reflect"
	"runtime"
	"strings"
	"testing"
	"time"

	"dfolauncher/internal/logbus"
	"dfolauncher/internal/proc"
)

// 下面是两版 dfolauncher 的**实际** usage（原样抄自 `dfolauncher.exe --help` 的输出），
// 能力探测的判别力就靠它们的差异来锁定：
//
//   - 旧构建（整合包里现在那一份，2026-10-05）只认 stop / start-storage / check；
//   - 新构建（Stage 1-3 之后）多了 launch，而 launch 那一段里还会出现 launch_local.py、
//     --server-only 等词 —— 词元匹配必须不被它们干扰。
const (
	orchestratorHelpOldBuild = `dfolauncher — DFO 115us orchestration

Usage:
  dfolauncher stop  [--root <path>] [--dry-run]
  dfolauncher start-storage [--root <path>] [--dry-run]
  dfolauncher check [--root <path>] [--server-only|--client-only] [--source-build] [--json-mode]

Flags:
  --root      repository root (default: the current directory, which is where the
              .cmd entry points cd to)
  --dry-run   print every action without performing it
`

	orchestratorHelpNewBuild = `dfolauncher — DFO 115us orchestration

Usage:
  dfolauncher stop  [--root <path>] [--dry-run]
  dfolauncher start-storage [--root <path>] [--dry-run]
  dfolauncher check [--root <path>] [--server-only|--client-only] [--source-build] [--json-mode]
  dfolauncher launch --check|--dry-run [--root <path>]
                    [--server-only|--client-only|--storage-only]
                    [--json-mode|--repair-profile <path>] [--source-build]
  dfolauncher launch [--root <path>] [--tag <name>]

Flags:
  --root      repository root (default: the current directory, which is where the
              .cmd entry points cd to)
  --dry-run   print every action without performing it
  --tag       pin the session tag (default: built from the clock)

launch decides the session before anything starts: it reads the same configuration,
validates the same profile and checks the same dependencies as
scripts/launch_local.py, and --check prints the same four lines.
`
)

// stubOrchestratorHelp 把"跑 --help 看它支持什么"换成一份查表实现，返回恢复函数。
//
// 真实的探测要起进程，而单测里没法凭空造一份能跑的 PE 文件；探测与选择本身就是两个
// 可分离的关注点 —— 这里只替换"程序的回答"，候选路径、存在性判断、词元匹配、argv 组装
// 全部仍走真代码。
func stubOrchestratorHelp(fn func(exe string) (string, bool)) func() {
	old := probeOrchestratorHelp
	probeOrchestratorHelp = fn
	return func() { probeOrchestratorHelp = old }
}

// writeOrchestratorStub 在标准位置放一份"文件存在"的替身（内容无所谓：纯选择逻辑不会执行它），
// 返回它的路径。
func writeOrchestratorStub(t *testing.T, root, name string) string {
	t.Helper()
	path := filepath.Join(root, "server", "work", "dfo-lan", "bin", name)
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, []byte("stub"), 0o644); err != nil {
		t.Fatal(err)
	}
	return path
}

// orchestratorUTF8Output 造一条"把给定文本原样写到 stdout、然后以 1 退出"的 cmd 命令。
//
// 为什么不用 `cmd /c echo 中文`：cmd 会按当前**控制台代码页**把命令行里的中文转码后再写管道
// （本机 chcp=936，实测 echo 出来的字节是 GBK 的 c8b1c9d9，加 `chcp 65001>nul &` 也不改变），
// 而真实的编排程序是 Go 二进制、只写 UTF-8。用 echo 时断言拿到的永远是乱码 —— 红在夹具上，
// 与被测逻辑无关，且在简中 Windows 上必挂。`type` 逐字节复制、不转码，字节形状与真实 CLI 一致。
//
// tailNewline=false 用来模拟"最后一行没有换行结尾"（stdout 被强制关闭那种）。
func orchestratorUTF8Output(t *testing.T, root string, body string, tailNewline bool) *exec.Cmd {
	t.Helper()
	if tailNewline {
		body += "\r\n"
	}
	const name = "orchestrator-stdout.utf8"
	if err := os.WriteFile(filepath.Join(root, name), []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	// 相对文件名 + 逐参数传：runGoLauncher 会把 cmd.Dir 设成同一个 root，
	// 而把整条命令塞成一个字符串时，cmd 的引号剥离规则会咬坏带空格的临时目录路径
	// （实测报"文件名、目录名或卷标语法不正确"）。
	return exec.Command("cmd", "/c", "type", name, "&&", "exit", "1")
}

// orchestratorCase 是"选谁"表的一行：binaries 决定哪些候选真的落地，
// helpFor 是探测对每个候选（按文件名）的回答 —— 不在表里 = 探测失败（起不来/被杀软挂起）。
type orchestratorCase struct {
	name     string
	binaries []string
	helpFor  map[string]string
	// wantGo 为真时 wantName 是应选中的候选文件名
	wantGo   bool
	wantName string
}

func runOrchestratorCase(t *testing.T, tc orchestratorCase, sub string) {
	t.Helper()
	root := t.TempDir()
	for _, name := range tc.binaries {
		writeOrchestratorStub(t, root, name)
	}

	var probed []string
	restore := stubOrchestratorHelp(func(exe string) (string, bool) {
		base := filepath.Base(exe)
		probed = append(probed, base)
		help, ok := tc.helpFor[base]
		return help, ok
	})
	t.Cleanup(restore)

	got, ok := resolveOrchestrator(root, sub)
	if ok != tc.wantGo {
		t.Fatalf("resolveOrchestrator(%q) 选中 = %v（%q），want %v", sub, ok, got, tc.wantGo)
	}
	if tc.wantGo {
		want := filepath.Join(root, "server", "work", "dfo-lan", "bin", tc.wantName)
		if got != want {
			t.Fatalf("选中的路径 = %q，want %q", got, want)
		}
	} else if got != "" {
		t.Fatalf("回退时不该给出路径，got %q", got)
	}
	// 文件不存在时不该白白起一次探测进程
	wantProbed := len(tc.binaries) > 0
	if (len(probed) > 0) != wantProbed {
		t.Fatalf("探测调用 = %v，wantProbed = %v", probed, wantProbed)
	}
	// 探测必须逐个候选试，且只试到"选中的那个"为止
	if wantProbed && probed[0] != tc.binaries[0] {
		t.Fatalf("应按候选顺序探测，实际顺序 %v（binaries=%v）", probed, tc.binaries)
	}
	if tc.wantGo && probed[len(probed)-1] != tc.wantName {
		t.Fatalf("最后一个被探测的应是选中的那个，probed=%v wantName=%q", probed, tc.wantName)
	}
}

// TestResolveOrchestratorForLaunch 是"启动路径选谁"的核心表：
// 只有 dfolauncher 存在**且它自述支持 launch** 才选中；其余情形一律落空（调用方报错，见
// runLauncher）——2026-10-05 业主决策之后没有 Python 回退可退。
func TestResolveOrchestratorForLaunch(t *testing.T) {
	cases := []orchestratorCase{
		{
			name:     "有 .exe 且自述支持 launch → Go",
			binaries: []string{"dfolauncher.exe"},
			helpFor:  map[string]string{"dfolauncher.exe": orchestratorHelpNewBuild},
			wantGo:   true,
			wantName: "dfolauncher.exe",
		},
		{
			name:     "有 .exe 但只是旧构建（不该被误用）→ 落空",
			binaries: []string{"dfolauncher.exe"},
			helpFor:  map[string]string{"dfolauncher.exe": orchestratorHelpOldBuild},
			wantGo:   false,
		},
		{
			name:     "没有二进制 → 落空",
			binaries: nil,
			helpFor:  nil,
			wantGo:   false,
		},
		{
			name:     "有二进制但探测失败（起不来/被挂起）→ 落空",
			binaries: []string{"dfolauncher.exe"},
			helpFor:  map[string]string{},
			wantGo:   false,
		},
		{
			name:     "只有无扩展名的同名文件（非 Windows 布局）→ Go",
			binaries: []string{"dfolauncher"},
			helpFor:  map[string]string{"dfolauncher": orchestratorHelpNewBuild},
			wantGo:   true,
			wantName: "dfolauncher",
		},
		{
			name:     ".exe 是旧构建、无扩展名那份支持 launch → 继续试到它",
			binaries: []string{"dfolauncher.exe", "dfolauncher"},
			helpFor: map[string]string{
				"dfolauncher.exe": orchestratorHelpOldBuild,
				"dfolauncher":     orchestratorHelpNewBuild,
			},
			wantGo:   true,
			wantName: "dfolauncher",
		},
	}

	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			runOrchestratorCase(t, tc, "launch")
		})
	}
}

// TestResolveOrchestratorForStop 是停止路径的同款表。
//
// 特别注意"旧构建"这一格：它**支持 stop 但不支持 launch**（整合包里常见的那种），
// 所以停止仍能走 Go、启动会直接报错 —— 两条路径各判各的，不能共用一个"程序可用"的结论。
func TestResolveOrchestratorForStop(t *testing.T) {
	cases := []orchestratorCase{
		{
			name:     "新构建自述支持 stop → Go",
			binaries: []string{"dfolauncher.exe"},
			helpFor:  map[string]string{"dfolauncher.exe": orchestratorHelpNewBuild},
			wantGo:   true,
			wantName: "dfolauncher.exe",
		},
		{
			name:     "旧构建也支持 stop → Go",
			binaries: []string{"dfolauncher.exe"},
			helpFor:  map[string]string{"dfolauncher.exe": orchestratorHelpOldBuild},
			wantGo:   true,
			wantName: "dfolauncher.exe",
		},
		{
			name:     "usage 里没有 stop 字样 → 落空",
			binaries: []string{"dfolauncher.exe"},
			helpFor: map[string]string{
				"dfolauncher.exe": "dfolauncher — usage:\n  dfolauncher check [--root <path>]\n",
			},
			wantGo: false,
		},
		{
			name:     "没有二进制 → 落空",
			binaries: nil,
			helpFor:  nil,
			wantGo:   false,
		},
	}

	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			runOrchestratorCase(t, tc, "stop")
		})
	}
}

// TestHelpSupportsSubcommandMatchesWholeTokens 锁定词元匹配：usage 里出现别的词里带
// launch（launch_local.py、--launch、launches）都不算"支持 launch"。
func TestHelpSupportsSubcommandMatchesWholeTokens(t *testing.T) {
	cases := []struct {
		name string
		help string
		sub  string
		want bool
	}{
		{"子命令独立成词", "  dfolauncher launch --check\n", "launch", true},
		{"出现在句子中间", "it reads scripts/launch_local.py, and launch is listed\n", "launch", true},
		{"只有下划线变体", "scripts/launch_local.py\n", "launch", false},
		{"只有带横线的开关", "  dfolauncher --launch\n", "launch", false},
		{"带 - 的开关独立成词", "  --server-only\n", "--server-only", true},
		{"旧构建没有 launch", orchestratorHelpOldBuild, "launch", false},
		{"新构建有 launch", orchestratorHelpNewBuild, "launch", true},
		{"两版都有 stop", orchestratorHelpOldBuild, "stop", true},
		{"空子命令", orchestratorHelpNewBuild, "", false},
		{"空输出", "", "launch", false},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			if got := helpSupportsSubcommand(tc.help, tc.sub); got != tc.want {
				t.Fatalf("helpSupportsSubcommand(%q, %q) = %v，want %v", tc.help, tc.sub, got, tc.want)
			}
		})
	}
}

// TestOrchestratorArgs 锁定交给 dfolauncher 的命令行：开关拼错/顺序错都会让编排程序
// 以 exit 2 退出（flag 包不认的参数），玩家侧只看到"会话编排异常退出"。
func TestOrchestratorArgs(t *testing.T) {
	cases := []struct {
		name        string
		root        string
		mode        string
		sourceBuild bool
		want        []string
	}{
		{
			name: "调试档（interactive）什么都不加",
			root: `C:\115us\115`,
			mode: ModeInteractive,
			want: []string{"launch", "--root", `C:\115us\115`},
		},
		{
			name: "仅服务端",
			root: `C:\115us\115`,
			mode: ModeServerOnly,
			want: []string{"launch", "--root", `C:\115us\115`, "--server-only"},
		},
		{
			name:        "源码构建",
			root:        `C:\115us\115`,
			mode:        ModeInteractive,
			sourceBuild: true,
			want:        []string{"launch", "--root", `C:\115us\115`, "--source-build"},
		},
		{
			name:        "仅服务端 + 源码构建（两个开关都要透传）",
			root:        `C:\115us\115`,
			mode:        ModeServerOnly,
			sourceBuild: true,
			want:        []string{"launch", "--root", `C:\115us\115`, "--server-only", "--source-build"},
		},
		{
			name: "默认档（compat）走完整链路：不带 --server-only（客户端由编排程序自己拉起来）",
			root: "/opt/115us",
			mode: ModeCompat,
			want: []string{"launch", "--root", "/opt/115us"},
		},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			got := orchestratorLaunchArgs(tc.root, tc.mode, tc.sourceBuild)
			if !reflect.DeepEqual(got, tc.want) {
				t.Fatalf("orchestratorLaunchArgs = %v，want %v", got, tc.want)
			}
		})
	}

	if got, want := orchestratorStopArgs(`C:\115us\115`), []string{"stop", "--root", `C:\115us\115`}; !reflect.DeepEqual(got, want) {
		t.Fatalf("orchestratorStopArgs = %v，want %v", got, want)
	}

	// 默认档（「开始游戏」）与调试档下发的是**同一条完整链路**：都不带 --server-only。
	// 这条断言是"启动器不再自己拉一遍客户端"的前提 —— 带了 --server-only 就等于"客户端没人拉"，
	// 而业主真机上客户端消失的现场正是从那里来的。
	interactive := orchestratorLaunchArgs(`C:\115us\115`, ModeInteractive, false)
	compat := orchestratorLaunchArgs(`C:\115us\115`, ModeCompat, false)
	if !reflect.DeepEqual(compat, interactive) {
		t.Fatalf("默认档与调试档应下发同一条完整链路：compat=%v interactive=%v", compat, interactive)
	}
	for _, arg := range compat {
		if arg == "--server-only" {
			t.Fatalf("完整链路绝不能带 --server-only：%v", compat)
		}
	}
	// 候选路径的落点必须与服务端约定一致（两份：Windows 的 .exe 与跨平台的无扩展名）
	if got, want := OrchestratorCandidates(`C:\115us\115`), []string{
		`C:\115us\115\server\work\dfo-lan\bin\dfolauncher.exe`,
		`C:\115us\115\server\work\dfo-lan\bin\dfolauncher`,
	}; !reflect.DeepEqual(got, want) {
		t.Fatalf("goOrchestratorCandidates = %v，want %v", got, want)
	}
}

// TestRunOrchestratorHelpMergesStderr 锁定一个"不测就会踩"的细节：usage 写在 stderr 上。
//
// 现实原型：服务端 cmd/dfolauncher 的 usage 是 fmt.Fprint(os.Stderr, …)，旧构建也一样
// （实测 `dfolauncher.exe --help` 的全文都在 stderr）。一旦有人把 CombinedOutput 改成
// Output（只看 stdout），能力探测会**永远**探不到 launch，整条启动链路会直接失败在
// "缺少服务端 Go 编排 CLI"，而真正的原因是探测写错了。
//
// 这里拿系统自带的 where.exe 当替身：它把提示写在 stderr 上、退出码非 0
// （顺带覆盖"非零退出但有输出仍算可探测"这一条）。
func TestRunOrchestratorHelpMergesStderr(t *testing.T) {
	if runtime.GOOS != "windows" {
		t.Skip("where.exe 只在 Windows 上可作为替身")
	}
	probe, err := exec.LookPath("where")
	if err != nil {
		t.Skipf("系统里找不到 where.exe：%v", err)
	}
	stdoutOnly, _ := exec.Command(probe, "--help").Output()
	if len(bytes.TrimSpace(stdoutOnly)) != 0 {
		t.Skip("这份 where.exe 的提示不在 stderr 上，无法用它验证合并行为")
	}

	merged, ok := runOrchestratorHelp(probe)
	if !ok {
		t.Fatal("有输出就应算可探测：退出码非 0 不代表探不到（旧构建的 usage 就在非零退出上）")
	}
	if strings.TrimSpace(merged) == "" {
		t.Fatal("stderr 的输出没有被合并进来（是不是把 CombinedOutput 改成了 Output？）")
	}
}

// TestRunLauncherErrorsWhenGoCannotStart 覆盖"能力探测过了、但真去执行时进程起不来"：
// 这里是内容为 stub 的假 PE（Windows 上 CreateProcess 直接报"不是有效的 Win32 应用程序"）。
//
// 2026-10-05 业主决策"不要有回退路线了"之后，这里**必须报错**（且错误里要能看出是哪份程序、
// 什么原因），而不是悄悄换一条 Python 路径去跑 —— 那正是本次改动删掉的行为。
func TestRunLauncherErrorsWhenGoCannotStart(t *testing.T) {
	root := t.TempDir()
	exe := writeOrchestratorStub(t, root, "dfolauncher.exe")
	restore := stubOrchestratorHelp(func(string) (string, bool) {
		return orchestratorHelpNewBuild, true
	})
	t.Cleanup(restore)

	log := logbus.New(50)
	s := New(root, log, nil)
	err := s.runLauncher(ModeServerOnly, nil)
	if err == nil {
		t.Fatal("编排程序起不来时必须报错（没有回退路线可退）")
	}
	if !strings.Contains(err.Error(), "无法启动会话编排 CLI") || !strings.Contains(err.Error(), exe) {
		t.Fatalf("错误应指出是哪份程序起不来，实际：%v", err)
	}
	if got := s.RunDir(); got != "" {
		t.Fatalf("没有拿到 session 目录时不该记下运行目录，got %q", got)
	}

	texts := logTexts(log)
	assertLogContains(t, texts, "[启动] 会话编排：Go（dfolauncher launch）")
	assertNoPythonMentions(t, texts)
}

// TestRunLauncherMissingOrchestratorErrors 覆盖"盘上根本没有编排程序"：
// 必须直接给出可执行的错误（去哪儿拿这份程序），**不**浪费一次探测进程，也不再去找 Python。
func TestRunLauncherMissingOrchestratorErrors(t *testing.T) {
	root := t.TempDir()
	probed := 0
	restore := stubOrchestratorHelp(func(string) (string, bool) {
		probed++
		return orchestratorHelpNewBuild, true
	})
	t.Cleanup(restore)

	log := logbus.New(50)
	s := New(root, log, nil)
	err := s.runLauncher(ModeInteractive, nil)
	if err == nil {
		t.Fatal("没有编排程序时应直接报错")
	}
	for _, want := range []string{"缺少服务端 Go 编排 CLI", "launch", "server-bin", "更新"} {
		if !strings.Contains(err.Error(), want) {
			t.Fatalf("错误里应包含 %q（可执行的更新指引），实际：%v", want, err)
		}
	}
	if probed != 0 {
		t.Fatalf("没有候选文件时不该起进程探测，实际探测 %d 次", probed)
	}
	assertNoPythonMentions(t, logTexts(log))
}

// TestRunLauncherRejectsOutdatedOrchestrator 覆盖**最常见**的那种坏法：文件在、但它是不认
// launch 的旧构建（只支持 stop / check）。以前这会静默退回 Python，现在必须明确报错并把
// "更新服务端程序"作为唯一出路 —— 否则玩家会以为环境是好的，直到某天 Python 没了才发现。
func TestRunLauncherRejectsOutdatedOrchestrator(t *testing.T) {
	root := t.TempDir()
	exe := writeOrchestratorStub(t, root, "dfolauncher.exe")
	probed := 0
	restore := stubOrchestratorHelp(func(string) (string, bool) {
		probed++
		return orchestratorHelpOldBuild, true
	})
	t.Cleanup(restore)

	log := logbus.New(50)
	s := New(root, log, nil)
	err := s.runLauncher(ModeInteractive, nil)
	if err == nil {
		t.Fatal("旧构建（不支持 launch）必须报错")
	}
	if !strings.Contains(err.Error(), "缺少服务端 Go 编排 CLI") || !strings.Contains(err.Error(), exe) {
		t.Fatalf("错误应说明这份旧构建不支持 launch 并给出路径，实际：%v", err)
	}
	if probed != 1 {
		t.Fatalf("应恰好探测一次（探测到了就不必重试），实际 %d 次", probed)
	}
	texts := logTexts(log)
	// 关键：判定失败时**不能**留下"这次走了 Go 编排"的引擎行 —— 否则日志会自相矛盾。
	for _, text := range texts {
		if strings.Contains(text, "会话编排：Go") {
			t.Fatalf("旧构建没被采用，不该出现引擎行：%q", text)
		}
	}
	assertNoPythonMentions(t, texts)
}

// TestStopOrchestrationFailedRunKeepsSafetyNet 覆盖停止路径的调度与可观测性：
// 编排程序在盘上、也自述支持 stop，但跑不起来（这里是假 PE）时，必须留下"编排没跑完"这条线索，
// 好让玩家报"停不下来"时知道该看谁的输出 —— 而不是像以前那样再回退一次 Python。
//
// 这里只调 runStopOrchestration：它是纯调度，不碰 stopFlow 里那些有副作用的强动作
// （结束客户端进程树、并发强杀服务端镜像名），因此本机真的跑着环境时也能安全执行。
func TestStopOrchestrationFailedRunKeepsSafetyNet(t *testing.T) {
	root := t.TempDir()
	writeOrchestratorStub(t, root, "dfolauncher.exe")
	restore := stubOrchestratorHelp(func(string) (string, bool) {
		return orchestratorHelpNewBuild, true
	})
	t.Cleanup(restore)

	log := logbus.New(50)
	s := New(root, log, nil)
	if s.runStopOrchestration() {
		t.Fatal("编排跑不起来时不该报告「已执行完成」")
	}

	texts := logTexts(log)
	assertLogContains(t, texts, "[停止] 编排：Go（dfolauncher stop）")
	assertLogContains(t, texts, "编排未完成停止")
	// 关键：编排失败后不再另起一条 Python 路径，收尾交给 stopFlow 的端口复核 + 存储兜底。
	assertNoPythonMentions(t, texts)
}

// TestStopOrchestrationMissingCLIWarnsAndKeepsGoing 覆盖"没有编排程序"时的停止：
// 报告一条可执行的错误线索（去哪儿更新服务端程序），**不**浪费一次探测进程，也**不**去找 Python。
//
// 注意这里返回 false 而不是让停止整体失败：停止是"能把环境停下来"的安全动作，缺程序时仍由
// stopFlow 里那条不依赖任何外部程序的端口复核收尾。
func TestStopOrchestrationMissingCLIWarnsAndKeepsGoing(t *testing.T) {
	root := t.TempDir()
	probed := 0
	restore := stubOrchestratorHelp(func(string) (string, bool) {
		probed++
		return orchestratorHelpNewBuild, true
	})
	t.Cleanup(restore)

	log := logbus.New(50)
	s := New(root, log, nil)
	if s.runStopOrchestration() {
		t.Fatal("没有编排程序时不该报告「已执行完成」")
	}
	if probed != 0 {
		t.Fatalf("没有候选文件时不该起进程探测，实际探测 %d 次", probed)
	}
	texts := logTexts(log)
	assertLogContains(t, texts, "缺少服务端 Go 编排 CLI")
	assertLogContains(t, texts, "stop 子命令")
	assertLogContains(t, texts, "server-bin")
	assertNoPythonMentions(t, texts)
}

// TestAdoptRunDirWhenOrchestratorDoesNotAnnounce 覆盖一个跨仓库差异的补偿：
// `dfolauncher launch --server-only` 不打印 `Logs:`，而 compat（默认）档走的正是 --server-only。
// 没有这条补偿，本次会话目录就会从日志里消失、client-direct.out 不落盘、client.log 检查被跳过
// —— 对玩家就是"升级后诊断变弱"。
func TestAdoptRunDirWhenOrchestratorDoesNotAnnounce(t *testing.T) {
	root := t.TempDir()
	base := filepath.Join(root, "server", "work", "dfo-lan", "runtime")
	older := filepath.Join(base, "roles_old_20261004_101010_000000_next37")
	newest := filepath.Join(base, "roles_go_20261005_101010_000000_next37")
	for _, dir := range []string{older, newest, filepath.Join(base, "storage")} {
		if err := os.MkdirAll(dir, 0o755); err != nil {
			t.Fatal(err)
		}
	}
	past := time.Now().Add(-time.Hour)
	if err := os.Chtimes(older, past, past); err != nil {
		t.Fatal(err)
	}

	log := logbus.New(50)
	s := New(root, log, nil)
	s.adoptRunDirIfMissing()
	if got := s.RunDir(); got != newest {
		t.Fatalf("没拿到 Logs: 时应按最新 roles_* 目录推定，got %q want %q", got, newest)
	}
	assertLogContains(t, logTexts(log), "按最新会话目录推定")

	// 已经有本次会话目录（例如编排自己打印了 Logs:）时绝不覆盖
	s.setRunDir(older)
	s.adoptRunDirIfMissing()
	if got := s.RunDir(); got != older {
		t.Fatalf("已有目录时不该被覆盖，got %q", got)
	}

	// runtime 下什么都没有（编排只做了预检）时保持为空，不编造
	empty := New(t.TempDir(), logbus.New(10), nil)
	empty.adoptRunDirIfMissing()
	if got := empty.RunDir(); got != "" {
		t.Fatalf("没有会话目录时不该编造，got %q", got)
	}
}

// stubOrchestratorCommand 把"创建会话编排进程"这一步换成替身（生产实现即 proc.Command），
// 返回恢复函数。抽这个注入点是为了证明"完整链路只等会话就绪、绝不整局等待"：
// 真起一份 dfolauncher 需要网关、客户端与管理员权限，测试机上既没有也不该有。
func stubOrchestratorCommand(fn func(string, ...string) *exec.Cmd) func() {
	old := orchestratorCommand
	orchestratorCommand = fn
	return func() { orchestratorCommand = old }
}

// stubSessionReady 替换"会话是不是真的起来了"的判据（测试机上没有真的客户端可等）。
func stubSessionReady(fn func() bool) func() {
	old := sessionReadyProbe
	sessionReadyProbe = fn
	return func() { sessionReadyProbe = old }
}

// awaitLog 等到日志里出现 want 为止（用于验证"交棒之后编排程序的退出仍有结论"）。
func awaitLog(t *testing.T, log *logbus.Bus, want string, within time.Duration) {
	t.Helper()
	deadline := time.Now().Add(within)
	for {
		for _, text := range logTexts(log) {
			if strings.Contains(text, want) {
				return
			}
		}
		if time.Now().After(deadline) {
			t.Fatalf("日志里始终没有 %q：%v", want, logTexts(log))
		}
		time.Sleep(20 * time.Millisecond)
	}
}

// TestStartFlowCompatUsesFullChainOrchestration 钉住默认档的新语义：
// compat（「开始游戏」）必须直接把盘上那份编排程序跑起来 —— 与两条路线入口脚本同一条路
// （`dfolauncher launch --root <包根>`，客户端由编排程序自己拉），而不是启动器再 exec 一遍
// DFO.exe。这里的替身不是有效 PE，所以"起不来"正是预期失败点，也正好说明失败发生在编排
// 这一步、而不是客户端那一步。
func TestStartFlowCompatUsesFullChainOrchestration(t *testing.T) {
	requireGatewayPortFree(t)

	root := t.TempDir()
	writeOrchestratorStub(t, root, "dfolauncher.exe")
	t.Cleanup(stubOrchestratorHelp(func(string) (string, bool) {
		return orchestratorHelpNewBuild, true
	}))

	log := logbus.New(200)
	s := New(root, log, nil)
	err := s.startFlow(ModeCompat, nil)
	if err == nil || !strings.Contains(err.Error(), "无法启动会话编排 CLI") {
		t.Fatalf("compat 档应走服务端编排的完整链路，实际 err=%v", err)
	}
	if _, detail := s.Status(); !strings.Contains(detail, "启动游戏网关与客户端") {
		t.Fatalf("compat 档的状态文案应是完整链路，实际 %q", detail)
	}

	texts := logTexts(log)
	assertLogContains(t, texts, "[启动] 会话编排：Go（dfolauncher launch，含客户端）")
	// 启动器那条"自己拼参数直启客户端"的路已经整体删除：日志里不该再有任何痕迹。
	for _, text := range texts {
		for _, bad := range []string{"兼容模式", "已直接启动客户端", "等待服务端就绪", "client-direct"} {
			if strings.Contains(text, bad) {
				t.Fatalf("启动器不再自己拉客户端，日志里不该出现 %q：%q", bad, text)
			}
		}
	}
	assertNoPythonMentions(t, texts)
}

// TestCompatLaunchHandsOverRunningSession 是本次改动的核心等待语义。
//
// 完整链路的编排程序会**带着客户端一直跑下去**（它看护客户端，客户端退出后才拆 WFP 隔离、
// 停网关），所以启动器只能等"会话真的起来了"，然后把进程留在后台 —— 等它整局退出就会把
// 180 秒预算花在一次正常启动上、报成"启动超时"，界面也一直停在启动中。
//
// 这条用例同时钉住三件事：argv 不带 --server-only（带了客户端就没人拉）、交接之后编排程序的
// 退出仍留下结论（日志有下文）、以及整条路上没有任何 Python 影子。
func TestCompatLaunchHandsOverRunningSession(t *testing.T) {
	root := t.TempDir()
	exe := writeOrchestratorStub(t, root, "dfolauncher.exe")
	t.Cleanup(stubOrchestratorHelp(func(string) (string, bool) {
		return orchestratorHelpNewBuild, true
	}))

	var gotExe string
	var gotArgs []string
	t.Cleanup(stubOrchestratorCommand(func(name string, args ...string) *exec.Cmd {
		gotExe, gotArgs = name, args
		// 一个真的、会自己退出的小进程当"编排程序"：它活着就代表客户端那边还没结束。
		return exec.Command("cmd", "/c", "ping", "-n", "5", "127.0.0.1")
	}))
	t.Cleanup(stubSessionReady(func() bool { return true }))

	log := logbus.New(200)
	s := New(root, log, nil)

	start := time.Now()
	if err := s.runLauncher(ModeCompat, nil); err != nil {
		t.Fatalf("会话已经起来之后不该报错：%v", err)
	}
	if elapsed := time.Since(start); elapsed > 10*time.Second {
		t.Fatalf("只该等会话就绪，实际等了 %v（疑似又改成等整局退出）", elapsed)
	}
	if gotExe != exe {
		t.Fatalf("起的不是盘上那份编排程序：%q，want %q", gotExe, exe)
	}
	if want := []string{"launch", "--root", root}; !reflect.DeepEqual(gotArgs, want) {
		t.Fatalf("编排参数 = %v，want %v", gotArgs, want)
	}

	texts := logTexts(log)
	assertLogContains(t, texts, "[启动] 会话编排：Go（dfolauncher launch，含客户端）")
	assertLogContains(t, texts, "完整链路已在后台运行")
	awaitLog(t, log, "会话编排已退出", 30*time.Second)
	assertNoPythonMentions(t, logTexts(log))
}

// TestServerOnlyLaunchStillWaitsForOrchestratorExit 锁住边界：只有"带客户端"的档才是会话宿主。
// 「仅启动服务端」没有客户端要等（客户端由玩家自行启动），语义保持原样：编排程序返回才算
// 这次启动调用结束，也绝不去问"客户端起来了没有"。
func TestServerOnlyLaunchStillWaitsForOrchestratorExit(t *testing.T) {
	root := t.TempDir()
	writeOrchestratorStub(t, root, "dfolauncher.exe")
	t.Cleanup(stubOrchestratorHelp(func(string) (string, bool) {
		return orchestratorHelpNewBuild, true
	}))
	t.Cleanup(stubOrchestratorCommand(func(string, ...string) *exec.Cmd {
		return exec.Command("cmd", "/c", "exit", "0")
	}))
	readyAsked := 0
	t.Cleanup(stubSessionReady(func() bool { readyAsked++; return true }))

	log := logbus.New(200)
	s := New(root, log, nil)
	if err := s.runLauncher(ModeServerOnly, nil); err != nil {
		t.Fatalf("编排正常退出时不该报错：%v", err)
	}
	if readyAsked != 0 {
		t.Fatalf("仅启动服务端的档不该走会话宿主交棒（判据被问了 %d 次）", readyAsked)
	}
	texts := logTexts(log)
	assertLogContains(t, texts, "[启动] 会话编排：Go（dfolauncher launch）")
	assertLogContains(t, texts, "会话编排执行完成")
	for _, text := range texts {
		if strings.Contains(text, "完整链路已在后台运行") {
			t.Fatalf("仅启动服务端时不该把编排程序留在后台：%q", text)
		}
	}
}

// TestRunLauncherFailureCarriesOrchestratorTail 锁定 2026-10-05 玩家真机暴露的问题：
// 编排 CLI 以 exit 1 退出时，启动器以前只报"会话编排异常退出：exit status 1"，
// **它自己打印的失败原因被丢掉了**，玩家与我们都没有线索。
//
// 这里用替身进程模拟 CLI：先打印若干行，再打印失败原因，最后 exit 1。断言：
//   - 返回的错误里带着失败原因原文（末尾若干行）；
//   - 那几行也照常进了启动日志（实时转写不因退出而丢缓冲）；
//   - 早于末尾 N 行的输出不会把错误撑爆（只带末尾）。
//
// 不真起服务端：替身进程只打印文本。
func TestRunLauncherFailureCarriesOrchestratorTail(t *testing.T) {
	root := t.TempDir()
	writeOrchestratorStub(t, root, "dfolauncher.exe")
	t.Cleanup(stubOrchestratorHelp(func(string) (string, bool) {
		return orchestratorHelpNewBuild, true
	}))
	t.Cleanup(stubOrchestratorCommand(func(string, ...string) *exec.Cmd {
		// 站在临时目录里跑，写的日志文件不会落进玩家目录。
		return orchestratorUTF8Output(t, root,
			"第一行：只是普通输出\r\n"+
				"缺少服务端程序：bin\\wireprobe-pvf.exe\r\n"+
				"存储初始化失败：无法连接数据库\r\n"+
				"启动失败：会话编排未完成", true)
	}))
	t.Cleanup(stubSessionReady(func() bool { return false }))

	log := logbus.New(200)
	s := New(root, log, nil)
	err := s.runLauncher(ModeServerOnly, nil)
	if err == nil {
		t.Fatal("CLI 以 exit 1 退出时必须报错")
	}
	msg := err.Error()
	// 1) 摘要与退出原因照旧在。
	for _, want := range []string{"会话编排异常退出", "exit status 1", "dfolauncher.exe"} {
		if !strings.Contains(msg, want) {
			t.Fatalf("错误里应当有 %q，实际：\n%s", want, msg)
		}
	}
	// 2) 关键：CLI 自己打印的原因必须带出来。
	for _, want := range []string{
		"编排输出末尾",
		"缺少服务端程序：bin\\wireprobe-pvf.exe",
		"存储初始化失败：无法连接数据库",
		"启动失败：会话编排未完成",
	} {
		if !strings.Contains(msg, want) {
			t.Fatalf("错误里应当带出编排输出原文 %q，实际：\n%s", want, msg)
		}
	}
	// 3) 状态栏文案也带原文（玩家截图里只有摘要的那条问题）。
	status := failedStatusText(err)
	for _, want := range []string{"启动失败：会话编排未完成", "exit status 1"} {
		if !strings.Contains(status, want) {
			t.Fatalf("状态栏文案里应当有 %q，实际：%q", want, status)
		}
	}
	if strings.Contains(status, "\n") {
		t.Fatalf("状态栏文案不该带换行（界面只放一行）：%q", status)
	}
	// 4) 实时转写没丢：那几行也在日志里（玩家翻日志能看到全文）。
	texts := strings.Join(logTexts(log), "\n")
	for _, want := range []string{"缺少服务端程序", "存储初始化失败", "启动失败：会话编排未完成"} {
		if !strings.Contains(texts, want) {
			t.Fatalf("日志里应当也有编排输出 %q，实际：\n%s", want, texts)
		}
	}
	// 把"失败时长什么样"原样打出来：交付报告要贴这段（业主看的就是它）。
	t.Logf("失败信息（原样）：\n%s", msg)
	t.Logf("状态栏文案（原样）：%s", status)
	t.Logf("日志面板（原样）：\n%s", texts)
}

// TestOrchestratorTailKeepsOnlyLastLines 锁定"只带末尾 N 行"：输出很长时错误不能被撑爆。
func TestOrchestratorTailKeepsOnlyLastLines(t *testing.T) {
	tail := proc.NewLineTail(orchestratorTailLines)
	for i := 0; i < 50; i++ {
		tail.Add(fmt.Sprintf("第 %d 行", i))
	}
	got := orchestratorTailDetail(tail)
	if !strings.Contains(got, "第 49 行") || !strings.Contains(got, "第 30 行") {
		t.Fatalf("末尾 20 行应当都在，实际：\n%s", got)
	}
	if strings.Contains(got, "第 29 行") {
		t.Fatalf("超过 20 行的早期输出不该带出来，实际：\n%s", got)
	}
	if !strings.Contains(got, "编排输出末尾") {
		t.Fatalf("应当有明确的引导语，实际：\n%s", got)
	}
}

// TestOrchestratorTailWhenCLIPrintsNothing 覆盖"CLI 一个字都没输出就退出"：
// 必须如实说明，而不是让玩家以为"没采集到"。
func TestOrchestratorTailWhenCLIPrintsNothing(t *testing.T) {
	got := orchestratorTailDetail(proc.NewLineTail(orchestratorTailLines))
	if !strings.Contains(got, "没有任何输出就退出了") {
		t.Fatalf("应当说明「一个字都没输出」：%q", got)
	}
	// 只有空行也一样要说清楚。
	tail := proc.NewLineTail(orchestratorTailLines)
	tail.Add("")
	tail.Add("   ")
	if got := orchestratorTailDetail(tail); !strings.Contains(got, "只输出了空行") {
		t.Fatalf("只有空行时应当说明：%q", got)
	}
}

// TestFailedStatusTextShortAndSingleLine 锁定状态栏文案的形状：单行、有上限、带原文。
func TestFailedStatusTextShortAndSingleLine(t *testing.T) {
	long := strings.Repeat("很长的原因", 500)
	err := fmt.Errorf("启动失败：会话编排异常退出：exit status 1\n\n编排输出末尾：\n%s", long)
	got := failedStatusText(err)
	if strings.Contains(got, "\n") {
		t.Fatalf("状态栏文案必须单行：%q", got)
	}
	if n := len([]rune(got)); n > statusTailChars+1 { // +1 = 结尾的省略号
		t.Fatalf("状态栏文案超长（%d 字符 > %d）", n, statusTailChars)
	}
	if !strings.HasPrefix(got, "启动失败：会话编排异常退出") {
		t.Fatalf("状态栏文案应当以既有摘要开头：%q", got)
	}
	if failedStatusText(nil) != "" {
		t.Fatal("nil 错误应当返回空串")
	}
	// 没有"可能的原因"那段时，状态栏里必须能看到编排程序自己打印的原因
	// （业主截图里那一行没有任何原因，正是这条要防的）。
	plain := fmt.Errorf("启动失败：会话编排异常退出（尚未进入会话，CLI：C:\\x\\dfolauncher.exe）：exit status 1" +
		"\n\n编排输出末尾：\n存储初始化失败：无法连接数据库\n启动失败：会话编排未完成")
	plainText := failedStatusText(plain)
	for _, want := range []string{"启动失败：会话编排未完成", "存储初始化失败"} {
		if !strings.Contains(plainText, want) {
			t.Fatalf("状态栏文案里应当有编排输出 %q，实际：%q", want, plainText)
		}
	}
}

// TestRunLauncherLastLineWithoutNewlineNotLost 锁定"退出前那段缓冲不会丢"：
// CLI 最后一行**没有换行结尾**（stdout 被强制关闭、或它自己只写了半行）时，那半行也必须
// 出现在失败原因里 —— 关键是 cmd.Wait 之后、done 收口之前那次 sink.Flush()。
func TestRunLauncherLastLineWithoutNewlineNotLost(t *testing.T) {
	root := t.TempDir()
	writeOrchestratorStub(t, root, "dfolauncher.exe")
	t.Cleanup(stubOrchestratorHelp(func(string) (string, bool) {
		return orchestratorHelpNewBuild, true
	}))
	t.Cleanup(stubOrchestratorCommand(func(string, ...string) *exec.Cmd {
		// 末尾**不带**换行：走 UTF-8 文件 + type（echo 那条路在本机是 GBK，见 orchestratorUTF8Output）。
		return orchestratorUTF8Output(t, root, "前半段失败原因\r\n末尾没有换行的原因", false)
	}))
	t.Cleanup(stubSessionReady(func() bool { return false }))

	log := logbus.New(100)
	s := New(root, log, nil)
	err := s.runLauncher(ModeServerOnly, nil)
	if err == nil {
		t.Fatal("CLI 以 exit 1 退出时必须报错")
	}
	if !strings.Contains(err.Error(), "末尾没有换行的原因") {
		t.Fatalf("没有换行结尾的最后一行也必须带出来（Flush 被漏了吗）：\n%s", err.Error())
	}
	if !strings.Contains(strings.Join(logTexts(log), "\n"), "末尾没有换行的原因") {
		t.Fatalf("没有换行的最后一行也必须进日志：\n%s", strings.Join(logTexts(log), "\n"))
	}
}

// TestPreSessionFailureCarriesThisAttemptsGatewayErr 钉住"还没进入会话就失败"时的可诊断性。
//
// 网关（wireprobe）是编排程序的子进程，它自己的失败原因**只**落在本次会话目录的 gateway.err 里，
// 编排程序转述过来的只有一句"网关进程在写出 ready.json 之前就退出了（退出即失败，请查
// gateway.err）" —— 玩家据此既不知道去哪儿看，也不知道看什么。
//
// 2026-10-05 业主真机（关闭游戏后重新点「开始游戏」的第一次）走的正是这条分支：
// 玩家看到的只有 "启动失败：会话编排异常退出（尚未进入会话…）：exit status 1" 加一条两屏长的
// 命令行，而真正的原因
//
//	listen tcp4 127.0.0.2:61857: bind: An attempt was made to access a socket in a way forbidden by its access permissions.
//
// 从头到尾没有出现在任何玩家看得见的报错里（它就躺在会话目录的 gateway.err 末尾）。
// 所以这条分支必须把**本次**会话日志的末尾一并带出来。
func TestPreSessionFailureCarriesThisAttemptsGatewayErr(t *testing.T) {
	const why = "listen tcp4 127.0.0.2:61857: bind: An attempt was made to access a socket in a way forbidden by its access permissions."

	// ① 本次会话目录（编排程序在本次启动之后新建）里的 gateway.err 必须出现在失败原因里。
	t.Run("本次会话的 gateway.err 要带出来", func(t *testing.T) {
		root := t.TempDir()
		writeOrchestratorStub(t, root, "dfolauncher.exe")
		t.Cleanup(stubOrchestratorHelp(func(string) (string, bool) {
			return orchestratorHelpNewBuild, true
		}))
		t.Cleanup(stubOrchestratorCommand(func(string, ...string) *exec.Cmd {
			// 编排程序在跑的时候新建自己的会话目录并写下网关的错误（真实链路就是这个顺序：
			// 目录先建、网关后失败）。
			dir := filepath.Join(root, "server", "work", "dfo-lan", "runtime",
				"roles_demo_20261005_203212_156217_next37")
			if err := os.MkdirAll(dir, 0o755); err != nil {
				t.Errorf("造会话目录失败：%v", err)
			}
			if err := os.WriteFile(filepath.Join(dir, "gateway.err"), []byte(why+"\n"), 0o644); err != nil {
				t.Errorf("写 gateway.err 失败：%v", err)
			}
			// 把目录 mtime 明确推到"之后"，否则这条夹具在 Windows 上是**抽签**：
			// 盘上时间戳取自系统时钟的粗节拍，而 runGoLauncher 里的 launchedAt 是精确取值，
			// 同一拍内建出来的目录 mtime 会等于甚至早于它，sessionLogDetailSince 的
			// `ModTime().After(since)` 就把本次目录当成"上次会话"跳过（本机实测 40 轮里 9 轮平拍）。
			// 真实编排程序建目录发生在拉起之后成百上毫秒，撞不上这个平拍，所以只修夹具、不动判定。
			stamp := time.Now().Add(time.Second)
			if err := os.Chtimes(dir, stamp, stamp); err != nil {
				t.Errorf("设会话目录时间失败：%v", err)
			}
			// 真的、立刻以非零码退出、且**不打印 Logs:** 的小进程：正是"还没进入会话就失败"。
			return exec.Command("cmd", "/c", "exit", "1")
		}))

		log := logbus.New(50)
		s := New(root, log, nil)
		err := s.runLauncher(ModeCompat, nil)
		if err == nil {
			t.Fatal("编排程序以非零码退出时必须报错")
		}
		if !strings.Contains(err.Error(), "尚未进入会话") {
			t.Fatalf("这条失败应当是「尚未进入会话」那一支：%v", err)
		}
		if !strings.Contains(err.Error(), why) {
			t.Fatalf("失败原因里必须带出本次会话的 gateway.err 原文（否则玩家只剩 exit status 1）：\n%s", err.Error())
		}
		if !strings.Contains(err.Error(), "本次会话日志") {
			t.Fatalf("带出来的日志要有明确出处（哪个文件）：\n%s", err.Error())
		}
		// 状态栏那一行是玩家唯一一定会看到的地方（见 failedStatusText）：它取错误文案的末尾，
		// 所以网关的原因必须落在末尾，玩家才不必点开日志面板。
		if status := failedStatusText(err); !strings.Contains(status, "bind: An attempt was made") {
			t.Fatalf("状态栏文案里也得有网关的原因（它取的是错误末尾）：%q", status)
		}
	})

	// ② 盘上只有**上一次**会话的旧目录时，绝不能把它的日志挂到这次失败上（那是指错方向）。
	t.Run("上一次会话的旧日志不能被误取", func(t *testing.T) {
		root := t.TempDir()
		writeOrchestratorStub(t, root, "dfolauncher.exe")
		t.Cleanup(stubOrchestratorHelp(func(string) (string, bool) {
			return orchestratorHelpNewBuild, true
		}))
		old := filepath.Join(root, "server", "work", "dfo-lan", "runtime",
			"roles_demo_20261005_100000_000000_next37")
		if err := os.MkdirAll(old, 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(filepath.Join(old, "gateway.err"), []byte("上一次会话的旧错误\n"), 0o644); err != nil {
			t.Fatal(err)
		}
		past := time.Now().Add(-time.Hour)
		if err := os.Chtimes(old, past, past); err != nil {
			t.Fatal(err)
		}
		t.Cleanup(stubOrchestratorCommand(func(string, ...string) *exec.Cmd {
			// 这次编排程序在预检阶段就退出了：它**没有**建本次会话目录。
			return exec.Command("cmd", "/c", "exit", "1")
		}))

		log := logbus.New(50)
		s := New(root, log, nil)
		err := s.runLauncher(ModeCompat, nil)
		if err == nil {
			t.Fatal("编排程序以非零码退出时必须报错")
		}
		if strings.Contains(err.Error(), "上一次会话的旧错误") {
			t.Fatalf("上一次会话的日志不该被挂到这次失败上：\n%s", err.Error())
		}
	})
}

func logTexts(log *logbus.Bus) []string {
	out := make([]string, 0, 16)
	for _, entry := range log.Snapshot() {
		out = append(out, entry.Text)
	}
	return out
}

func assertLogContains(t *testing.T, texts []string, want string) {
	t.Helper()
	for _, text := range texts {
		if strings.Contains(text, want) {
			return
		}
	}
	t.Fatalf("日志里应包含 %q，实际：%v", want, texts)
}

// assertNoPythonMentions 锁定"链路里不再有任何 Python 影子"这条硬约束：
// 日志里出现 python / launch_local / stop_environment / channel_probe 都说明回退（或对它的
// 依赖）又被接回来了。这是 2026-10-05 业主决策的可测形式。
func assertNoPythonMentions(t *testing.T, texts []string) {
	t.Helper()
	for _, text := range texts {
		low := strings.ToLower(text)
		for _, bad := range []string{"python", "launch_local", "stop_environment", "channel_probe"} {
			if strings.Contains(low, bad) {
				t.Fatalf("日志里不该再出现 %q 相关字样：%q", bad, text)
			}
		}
	}
}
