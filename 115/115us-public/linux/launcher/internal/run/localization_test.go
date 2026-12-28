package run

import (
	"context"
	"os"
	"os/exec"
	"path/filepath"
	"reflect"
	"strings"
	"testing"
	"time"

	"dfolauncher/internal/config"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/modtool"
)

// 汉化 dll 的注入通道（2026-10-05「把汉化接回完整链路」）：
// 客户端由服务端编排程序拉起，所以"注入 localization.dll"这件事经两个环境变量交给它。
//
// 这一组用例钉住四条边界：
//  1. 未启用汉化 → 环境原样、一次都不碰汉化资源（默认档行为一个字不变）；
//  2. 已启用汉化 + 宿主就位 → 环境里出现包装变量（用**真实实现**，不走替身）；
//  3. 已启用汉化 + 宿主不可用 → 明确报错（可执行文案），不静默降级；
//  4. 「仅启动服务端」不查汉化资源（那时客户端由玩家自己开，汉化开着也不该被挡）。
//
// 与 internal/run/orchestrator_test.go 同一手法：真实实现在缺资源时会去下载约 66 MB，
// 单测里换成替身（见 stubEnsureWrapper），跑测试绝不碰网络。

// 汉化启动宿主与 dll 的文件名（与 modtool 的内置清单条目一致，那两个常量不对包外导出）。
const (
	testWrapperHostName = "localization-host.exe"
	testWrapperDLLName  = "localization.dll"
)

// writeLocalizationEnabled 造出"已启用汉化"的现场：enabled 文件（内容必须是 "1\n"，
// 这就是 modtool.RuntimeEnabled 的判据）+ 可选的一对宿主文件；并把客户端目录写进启动器配置。
func writeLocalizationEnabled(t *testing.T, root string, withWrapper bool) (clientDir, host, dll string) {
	t.Helper()
	clientDir = filepath.Join(root, "client")
	dir := filepath.Join(clientDir, ".launcher-mods", "localization")
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, "enabled"), []byte("1\n"), 0o600); err != nil {
		t.Fatal(err)
	}
	if withWrapper {
		host = filepath.Join(dir, testWrapperHostName)
		dll = filepath.Join(dir, testWrapperDLLName)
		for _, path := range []string{host, dll} {
			if err := os.WriteFile(path, []byte("stub"), 0o700); err != nil {
				t.Fatal(err)
			}
		}
	}
	if _, err := config.SetClientDir(root, clientDir); err != nil {
		t.Fatal(err)
	}
	return clientDir, host, dll
}

// stubEnsureWrapper 把"补齐汉化启动宿主"换成替身，返回调用次数。
func stubEnsureWrapper(t *testing.T, fn func() (modtool.Wrapper, error)) *int {
	t.Helper()
	old := ensureLocalizationWrapper
	calls := 0
	ensureLocalizationWrapper = func(context.Context, string, string, string, func(int64, int64)) (modtool.Wrapper, error) {
		calls++
		return fn()
	}
	t.Cleanup(func() { ensureLocalizationWrapper = old })
	return &calls
}

// envLookup 取环境列表里某个键的值（找不到返回空串 + false）。
func envLookup(env []string, key string) (string, bool) {
	for _, entry := range env {
		if name, value, found := strings.Cut(entry, "="); found && strings.EqualFold(name, key) {
			return value, true
		}
	}
	return "", false
}

// 未启用汉化：三个档位的环境都必须原样返回，且一次都不该碰汉化资源（不 stat、更不下载）。
func TestLaunchEnvWithoutLocalizationIsUnchanged(t *testing.T) {
	root := t.TempDir()
	clientDir := filepath.Join(root, "client")
	if err := os.MkdirAll(clientDir, 0o755); err != nil {
		t.Fatal(err)
	}
	if _, err := config.SetClientDir(root, clientDir); err != nil {
		t.Fatal(err)
	}
	calls := stubEnsureWrapper(t, func() (modtool.Wrapper, error) {
		t.Error("未启用汉化时不该去补齐汉化资源")
		return modtool.Wrapper{}, nil
	})

	base := []string{"PATH=C:\\Windows", "DFO_ODYSSEY_MODE=0"}
	for _, mode := range []string{ModeCompat, ModeInteractive, ModeServerOnly} {
		s := New(root, logbus.New(20), nil)
		got, err := s.launchEnvWithLocalization(mode, base)
		if err != nil {
			t.Fatalf("%s：未启用汉化不该报错：%v", mode, err)
		}
		if !reflect.DeepEqual(got, base) {
			t.Fatalf("%s：未启用汉化时环境必须原样，got %v want %v", mode, got, base)
		}
	}
	if *calls != 0 {
		t.Fatalf("未启用汉化时补齐次数 = %d，want 0", *calls)
	}
}

// 已启用汉化且宿主就位：环境里出现两个包装变量，值就是盘上那两个文件（这里刻意用**真实实现**，
// 不走替身 —— 资源就位时必须只做几次 stat，绝不联网）。
func TestLaunchEnvInjectsWrapperWhenHostIsReady(t *testing.T) {
	root := t.TempDir()
	_, host, dll := writeLocalizationEnabled(t, root, true)

	log := logbus.New(50)
	s := New(root, log, nil)
	env, err := s.launchEnvWithLocalization(ModeCompat, []string{"PATH=C:\\Windows"})
	if err != nil {
		t.Fatalf("宿主就位时不该报错：%v", err)
	}
	if got, ok := envLookup(env, clientWrapperEnvKey); !ok || got != host {
		t.Fatalf("%s = %q（存在=%v），want %q", clientWrapperEnvKey, got, ok, host)
	}
	if got, ok := envLookup(env, clientWrapperDLLEnvKey); !ok || got != dll {
		t.Fatalf("%s = %q（存在=%v），want %q", clientWrapperDLLEnvKey, got, ok, dll)
	}
	// 原来的环境变量一个都不能丢（Session.Env 里的游戏模式开关等照旧传给编排程序）。
	if got, ok := envLookup(env, "PATH"); !ok || got != `C:\Windows` {
		t.Fatalf("原有环境变量被改动了：%v", env)
	}
	assertLogContains(t, logTexts(log), "客户端将由汉化启动宿主拉起")
}

// 已启用汉化但宿主/资源补齐不了：必须明确报错（说清去哪儿修、怎么关汉化），绝不静默放行。
func TestLaunchEnvErrorsWhenWrapperUnavailable(t *testing.T) {
	root := t.TempDir()
	writeLocalizationEnabled(t, root, false)
	calls := stubEnsureWrapper(t, func() (modtool.Wrapper, error) {
		return modtool.Wrapper{}, context.DeadlineExceeded
	})

	log := logbus.New(50)
	s := New(root, log, nil)
	env, err := s.launchEnvWithLocalization(ModeCompat, []string{"PATH=C:\\Windows"})
	if err == nil {
		t.Fatal("启用汉化而宿主不可用时必须报错（不能静默降级成没汉化的客户端）")
	}
	for _, want := range []string{"已启用汉化", "汉化启动宿主不可用", "MOD 工具", "关闭汉化", "deadline exceeded"} {
		if !strings.Contains(err.Error(), want) {
			t.Fatalf("错误里应包含 %q（可执行的修复指引），实际：%v", want, err)
		}
	}
	if got, ok := envLookup(env, clientWrapperEnvKey); ok {
		t.Fatalf("失败时不该留下包装变量：%q", got)
	}
	if *calls != 1 {
		t.Fatalf("补齐次数 = %d，want 1", *calls)
	}
}

// 已启用汉化但补齐给出了空路径（不该发生，真发生了也不能放行）：同样必须报错。
func TestLaunchEnvErrorsWhenWrapperPathsAreEmpty(t *testing.T) {
	root := t.TempDir()
	writeLocalizationEnabled(t, root, false)
	stubEnsureWrapper(t, func() (modtool.Wrapper, error) { return modtool.Wrapper{}, nil })

	s := New(root, logbus.New(20), nil)
	if _, err := s.launchEnvWithLocalization(ModeCompat, nil); err == nil ||
		!strings.Contains(err.Error(), "没能确定汉化启动宿主的位置") {
		t.Fatalf("空路径必须当成失败，实际 err=%v", err)
	}
}

// 「仅启动服务端」不涉及客户端，所以不查汉化资源、也不报错：汉化开着照样能只起服务端。
func TestServerOnlyLaunchNeverTouchesLocalization(t *testing.T) {
	root := t.TempDir()
	writeLocalizationEnabled(t, root, false)
	calls := stubEnsureWrapper(t, func() (modtool.Wrapper, error) {
		t.Error("仅启动服务端时不该去补齐汉化资源（客户端由玩家自己开）")
		return modtool.Wrapper{}, nil
	})

	base := []string{"PATH=C:\\Windows"}
	s := New(root, logbus.New(20), nil)
	env, err := s.launchEnvWithLocalization(ModeServerOnly, base)
	if err != nil {
		t.Fatalf("仅启动服务端不该因为汉化资源而失败：%v", err)
	}
	if !reflect.DeepEqual(env, base) {
		t.Fatalf("仅启动服务端时环境必须原样，got %v", env)
	}
	if *calls != 0 {
		t.Fatalf("补齐次数 = %d，want 0", *calls)
	}
}

// 端到端（启动器这一侧）：默认档 + 已启用汉化时，真正交给编排程序的那个进程里必须有包装变量
// —— 这是"汉化被接回完整链路"的可观测形式：汉化不生效时看这一处就能分清是启动器没传，
// 还是编排程序没认。
func TestStartFlowHandsWrapperEnvToOrchestrator(t *testing.T) {
	requireGatewayPortFree(t)

	root := t.TempDir()
	_, host, dll := writeLocalizationEnabled(t, root, true)
	writeOrchestratorStub(t, root, "dfolauncher.exe")
	t.Cleanup(stubOrchestratorHelp(func(string) (string, bool) {
		return orchestratorHelpNewBuild, true
	}))

	var started *exec.Cmd
	t.Cleanup(stubOrchestratorCommand(func(string, ...string) *exec.Cmd {
		// 一个真的、会自己退出的小进程当"编排程序"；env 由 runGoLauncher 在它返回之后设置，
		// 所以断言要等 startFlow 回来之后再读 started.Env。
		started = exec.Command("cmd", "/c", "ping", "-n", "2", "127.0.0.1")
		return started
	}))
	t.Cleanup(stubSessionReady(func() bool { return true }))

	log := logbus.New(200)
	s := New(root, log, nil)
	if err := s.startFlow(ModeCompat, nil); err != nil {
		t.Fatalf("默认档 + 已启用汉化不该失败：%v", err)
	}
	if started == nil {
		t.Fatal("编排程序没有被拉起")
	}
	// 编排出进程之后再读它的环境（Start 之前 cmd.Env 还没被赋值）。
	deadline := time.Now().Add(5 * time.Second)
	for started.Process == nil && time.Now().Before(deadline) {
		time.Sleep(10 * time.Millisecond)
	}
	got, ok := envLookup(started.Env, clientWrapperEnvKey)
	if !ok || got != host {
		t.Fatalf("编排程序的环境里应有 %s=%s，实际 %q（存在=%v）", clientWrapperEnvKey, host, got, ok)
	}
	if got, ok := envLookup(started.Env, clientWrapperDLLEnvKey); !ok || got != dll {
		t.Fatalf("编排程序的环境里应有 %s=%s，实际 %q（存在=%v）", clientWrapperDLLEnvKey, dll, got, ok)
	}
	t.Logf("编排程序（PID %d）的环境里：%s=%s，%s=%s",
		started.Process.Pid, clientWrapperEnvKey, host, clientWrapperDLLEnvKey, dll)

	// 那行"不经过汉化启动宿主"的警告已经由真实行为取代，不该再有。
	for _, text := range logTexts(log) {
		if strings.Contains(text, "不经过汉化启动宿主") {
			t.Fatalf("旧警告已被真实实现取代，不该再出现：%q", text)
		}
	}
	assertLogContains(t, logTexts(log), "客户端将由汉化启动宿主拉起")
}
