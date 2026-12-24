package proc

import "testing"

// 判定口径：`--help` 里的子命令必须按**独立词元**匹配。
//
// 这条口径必须与 internal/run（会话编排）和 internal/pvfprep（内层 PVF）里那两份实现一致：
// `launch_helper`、`--launch` 都不是"支持 launch"的证据，而 `--server-only` 不该被拆成两段。
func TestHelpNamesSubcommand(t *testing.T) {
	cases := []struct {
		name string
		help string
		sub  string
		want bool
	}{
		{"usage 里逐行列出", "dfolauncher stop\n  dfolauncher init-storage [--root <path>]\n", "init-storage", true},
		{"带前导开关的写法不是子命令名", "dfolauncher --server-only launch\n", "server-only", false},
		{"子命令是别的词的一部分", "init_storage_extra\n", "init-storage", false},
		{"只是开关前缀", "--init-storage\n", "init-storage", false},
		{"出现在注释/句子中间但确实是独立词元",
			"it reads scripts/launch_local.py, and launch is listed\n", "launch", true},
		{"下划线变体不算", "scripts/launch_local.py\n", "launch", false},
		{"没有该子命令", "dfolauncher stop\n", "init-storage", false},
		{"空 usage", "", "init-storage", false},
		{"空子命令", "init-storage\n", "", false},
	}
	for _, c := range cases {
		if got := HelpNamesSubcommand(c.help, c.sub); got != c.want {
			t.Errorf("%s：HelpNamesSubcommand(%q, %q) = %v，期望 %v", c.name, c.help, c.sub, got, c.want)
		}
	}
}

// ChooseSubcommand 是纯逻辑：第一个被 support 认可的就是它；support 为 nil 时一个都不选。
func TestChooseSubcommand(t *testing.T) {
	first, ok := ChooseSubcommand([]string{"a.exe", "b.exe"}, func(exe string) bool { return exe == "a.exe" })
	if !ok || first != "a.exe" {
		t.Errorf("选中 %q（ok=%v），期望 a.exe", first, ok)
	}
	second, ok := ChooseSubcommand([]string{"a.exe", "b.exe"}, func(exe string) bool { return exe == "b.exe" })
	if !ok || second != "b.exe" {
		t.Errorf("选中 %q（ok=%v），期望 b.exe", second, ok)
	}
	if _, ok := ChooseSubcommand([]string{"a.exe"}, func(string) bool { return false }); ok {
		t.Error("没有可用候选时不该声称选中了")
	}
	if _, ok := ChooseSubcommand([]string{"a.exe"}, nil); ok {
		t.Error("support 为 nil 时不该声称选中了")
	}
	if _, ok := ChooseSubcommand([]string{"", "a.exe"}, func(exe string) bool { return exe == "" }); ok {
		t.Error("空候选不该被选中")
	}
}
