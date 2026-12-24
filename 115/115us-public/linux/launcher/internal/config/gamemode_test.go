package config

import (
	"os"
	"path/filepath"
	"testing"
)

// 游戏模式三档：缺省「按角色」、读写往返、大小写/空白容忍、未知值收敛到默认档。
func TestGameModeRoundTrip(t *testing.T) {
	root := t.TempDir()
	if got := GameMode(root); got != GameModeAuto {
		t.Fatalf("缺省应为按角色，实际 %q", got)
	}
	if err := SetGameMode(root, GameModeOdyssey); err != nil {
		t.Fatal(err)
	}
	if got := GameMode(root); got != GameModeOdyssey {
		t.Fatalf("写入后应读回强制奥德赛，实际 %q", got)
	}
	if err := SetGameMode(root, "  Scenario  "); err != nil {
		t.Fatal(err)
	}
	if got := GameMode(root); got != GameModeScenario {
		t.Fatalf("应容忍大小写与空白，实际 %q", got)
	}
	if err := SetGameMode(root, "nonsense"); err != nil {
		t.Fatal(err)
	}
	if got := GameMode(root); got != GameModeAuto {
		t.Fatalf("未知值应回落到按角色，实际 %q", got)
	}
}

// 环境变量口径：只有强制档才注入 DFO_ODYSSEY_MODE。
// 「按角色」必须返回空串——设成 0 会把服务端短路成"所有角色都是剧情"。
func TestGameModeEnvAndLabel(t *testing.T) {
	if got := GameModeEnv(GameModeOdyssey); got != "DFO_ODYSSEY_MODE=1" {
		t.Errorf("强制奥德赛环境变量 = %q", got)
	}
	if got := GameModeEnv(GameModeScenario); got != "DFO_ODYSSEY_MODE=0" {
		t.Errorf("强制剧情环境变量 = %q", got)
	}
	if got := GameModeEnv(GameModeAuto); got != "" {
		t.Errorf("按角色不应注入任何环境变量，实际 %q", got)
	}
	if got := GameModeEnv(""); got != "" {
		t.Errorf("空值按默认档处理，应为空串，实际 %q", got)
	}
	if GameModeLabel(GameModeAuto) != "按角色（自动）" {
		t.Errorf("按角色标签 = %q", GameModeLabel(GameModeAuto))
	}
	if GameModeLabel(GameModeScenario) != "强制剧情" {
		t.Errorf("强制剧情标签 = %q", GameModeLabel(GameModeScenario))
	}
	if GameModeLabel(GameModeOdyssey) != "强制奥德赛" {
		t.Errorf("强制奥德赛标签 = %q", GameModeLabel(GameModeOdyssey))
	}
}

// 启动档位：缺省原生、往返、未知值收敛。
func TestLaunchModeRoundTrip(t *testing.T) {
	root := t.TempDir()
	if got := LaunchMode(root); got != LaunchModeNative {
		t.Fatalf("缺省应为原生启动，实际 %q", got)
	}
	if err := SetLaunchMode(root, LaunchModeDebug); err != nil {
		t.Fatal(err)
	}
	if got := LaunchMode(root); got != LaunchModeDebug {
		t.Fatalf("写入后应读回调试档，实际 %q", got)
	}
	if err := SetLaunchMode(root, "whatever"); err != nil {
		t.Fatal(err)
	}
	if got := LaunchMode(root); got != LaunchModeNative {
		t.Fatalf("未知值应回落到原生，实际 %q", got)
	}
	if LaunchModeLabel(LaunchModeDebug) != "调试模式（probe 链路）" {
		t.Errorf("调试档标签 = %q", LaunchModeLabel(LaunchModeDebug))
	}
}

// 两个设置项都在 launcher.settings.json 的 game 段里，互不覆盖，也不能弄丢其它字段。
func TestGameSettingsKeepOtherFields(t *testing.T) {
	root := t.TempDir()
	if err := SaveWindowState(root, 1000, 700, true); err != nil {
		t.Fatal(err)
	}
	if err := SetGameMode(root, GameModeOdyssey); err != nil {
		t.Fatal(err)
	}
	if err := SetLaunchMode(root, LaunchModeDebug); err != nil {
		t.Fatal(err)
	}
	w, h, mx := WindowState(root)
	if w != 1000 || h != 700 || !mx {
		t.Fatalf("窗口状态被破坏：%d x %d max=%v", w, h, mx)
	}
	if got := GameMode(root); got != GameModeOdyssey {
		t.Fatalf("模式 = %q", got)
	}
	if got := LaunchMode(root); got != LaunchModeDebug {
		t.Fatalf("档位 = %q", got)
	}
	// 反向：再写窗口状态也不该把 game 段弄丢
	if err := SaveWindowState(root, 1200, 800, false); err != nil {
		t.Fatal(err)
	}
	if got := GameMode(root); got != GameModeOdyssey {
		t.Fatalf("窗口状态写回后模式 = %q", got)
	}
	if got := LaunchMode(root); got != LaunchModeDebug {
		t.Fatalf("窗口状态写回后档位 = %q", got)
	}
}

// 按角色模式的能力判据（2026-10-05 业主决策"没有 python、不留回退"之后）。
//
// 以前这里读 channel_probe.py 里有没有 `odyssey_mode` 变量：缺失/旧版判否，界面据此自动回落
// 「强制奥德赛」。那条回退已删除 —— 启动链只剩 Go 编排（dfolauncher launch），它固定按角色存档
// 投影、不看 DFO_ODYSSEY_MODE，所以本函数恒为 true（root 非空时）。
func TestServerSupportsPerRoleMode(t *testing.T) {
	if ServerSupportsPerRoleMode("") {
		t.Fatal("空 root 应判否（调用方拿不到仓库根时不该假装支持）")
	}
	root := t.TempDir()
	if !ServerSupportsPerRoleMode(root) {
		t.Fatal("有 root 时应判支持：Go 编排固定按角色投影，不再依赖任何 Python 脚本")
	}
	// 即使盘上放着一个"旧版脚本"，也不该再影响判据（那个文件已不属于运行链）
	p := filepath.Join(root, "server", "work", "dfo_probe_tools", "channel_probe.py")
	if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(p, []byte("odyssey_mode = 1\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if !ServerSupportsPerRoleMode(root) {
		t.Fatal("不该再读 channel_probe.py 判能力（该文件已不属于运行链）")
	}
}


// 新手指引的完成状态：缺省 false（首次打开要演示一遍）、往返、不弄丢其它字段。
func TestOnboardingDoneRoundTrip(t *testing.T) {
	root := t.TempDir()
	if OnboardingDone(root) {
		t.Fatal("缺省应为未走过（首次打开时演示新手指引）")
	}
	if err := SetOnboardingDone(root, true); err != nil {
		t.Fatal(err)
	}
	if !OnboardingDone(root) {
		t.Fatal("写入后应读回已走过")
	}
	// 与其它设置项互不覆盖
	if err := SetGameMode(root, GameModeOdyssey); err != nil {
		t.Fatal(err)
	}
	if !OnboardingDone(root) {
		t.Fatal("写游戏模式不应把 onboarding 段弄丢")
	}
	if err := SetOnboardingDone(root, false); err != nil {
		t.Fatal(err)
	}
	if got := GameMode(root); got != GameModeOdyssey {
		t.Fatalf("写 onboarding 不应把游戏模式弄丢，实际 %q", got)
	}
	if OnboardingDone(root) {
		t.Fatal("可以重新置回未走过（供「重新播放新手指引」使用）")
	}
}
