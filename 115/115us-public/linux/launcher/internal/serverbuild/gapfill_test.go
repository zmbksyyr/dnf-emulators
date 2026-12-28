package serverbuild

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// writeModuleFile 在临时"模块根"下写一个文件，返回模块根。
func writeModuleFile(t *testing.T, rel, body string) string {
	t.Helper()
	root := t.TempDir()
	full := filepath.Join(root, filepath.FromSlash(rel))
	if err := os.MkdirAll(filepath.Dir(full), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(full, []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	return root
}

// 命中：重复定义的一份带 gap-filler 标记 ⇒ 报错里必须点名该文件、列出它补的每个符号，
// 并给出"删掉再编"的处置。
//
// 下面这份 out 是**真编出来的原文**，不是我照记忆写的：2026-10-06 在 D:\115US 的服务端源码树里
// 往 cmd/wireprobe/listen.go（上游文件、不带标记）临时塞了一份 openGameListeners /
// closeGameListeners，用 serverbuild.Build 那条命令与那套环境编 ./cmd/wireprobe 抓下来的。
// 验完 listen.go 已按原字节还原（与上游 blob 逐字节 cmp 相同，2543 字节）。
// 留着反斜杠路径与制表符缩进的"other declaration"行，是因为判据只在这两个形状上都成立才有意义：
// go 在 Windows 上打的是反斜杠，而 note 行若被当成第二条命中，处置里就会多出一个不是补齐件的文件名。
func TestDiagnoseRedeclareNamesTheGapFiller(t *testing.T) {
	root := writeModuleFile(t, "cmd/wireprobe/listen_group.go",
		"package main\n\n// 判据标记：gap-filler\n\nfunc openGameListeners(a string, n int) error { return nil }\n")
	out := "# dfolan/cmd/wireprobe\n" +
		"cmd\\wireprobe\\listen_group.go:29:6: openGameListeners redeclared in this block\n" +
		"\tcmd\\wireprobe\\listen.go:59:6: other declaration of openGameListeners\n" +
		"cmd\\wireprobe\\listen_group.go:79:6: closeGameListeners redeclared in this block\n" +
		"\tcmd\\wireprobe\\listen.go:61:6: other declaration of closeGameListeners\n"
	hint := diagnoseRedeclare(root, out)
	if hint == "" {
		t.Fatal("带 gap-filler 标记的重复定义应当被认出来")
	}
	for _, want := range []string{"cmd/wireprobe/listen_group.go", "openGameListeners", "closeGameListeners", "删掉"} {
		if !strings.Contains(hint, want) {
			t.Errorf("处置里应带 %q，实际：%s", want, hint)
		}
	}
	// 一个文件补两个符号时不能只报第一个：那样删完还以为差一个。
	if strings.Count(hint, "listen_group.go") != 1 {
		t.Errorf("同一文件应只列一次（两个符号并到一条里），实际：%s", hint)
	}
	// note 行（"other declaration of"）不能被当成第二条命中，否则会把上游那份 listen.go
	// 也写进"删掉这些文件"里 —— 那会让人删掉上游刚发的真定义。
	if strings.Contains(hint, "listen.go（") {
		t.Errorf("上游那份 listen.go 不该被列为待删的补齐件，实际：%s", hint)
	}
}

// 反例一：两份都是上游的文件 ⇒ 不替它下结论，原文交出去。
func TestDiagnoseRedeclareIgnoresUpstreamOnlyPair(t *testing.T) {
	root := writeModuleFile(t, "cmd/wireprobe/listen.go", "package main\n\nfunc f() {}\n")
	out := "cmd\\wireprobe\\listen.go:10:6: f redeclared in this block\n"
	if hint := diagnoseRedeclare(root, out); hint != "" {
		t.Fatalf("不带标记的文件不该被说成补齐件，实际：%s", hint)
	}
}

// 反例二：别的编译错误（比如缺定义）⇒ 一个字都不加。
func TestDiagnoseRedeclareNoHit(t *testing.T) {
	root := t.TempDir()
	out := "# dfolan/cmd/wireprobe\ncmd/wireprobe/main.go:191:16: undefined: openGameListeners\n"
	if hint := diagnoseRedeclare(root, out); hint != "" {
		t.Fatalf("非重复定义的失败不该给出处置，实际：%s", hint)
	}
}

// 路径判据：报错里的路径来自子进程输出，不能拿它去读模块根之外的东西。
func TestIsGapFillerRejectsOutsidePaths(t *testing.T) {
	root := writeModuleFile(t, "inside.go", "// gap-filler\n")
	if !isGapFiller(root, "inside.go") {
		t.Fatal("模块根下带标记的文件应被认出")
	}
	for _, rel := range []string{"", "/etc/passwd", "../inside.go", `..\inside.go`, "nope.go"} {
		if isGapFiller(root, rel) {
			t.Errorf("%q 不该被当成模块内的补齐件", rel)
		}
	}
}

// RemoveGapFillers：把 go 点名、且自报为补齐件的文件真的删掉（2026-10-06 业主：
// 「针对编译失败增加删除错误文件的自我修复能力」—— 从前只写在报错里让玩家自己删）。
//
// 三条边界一起钉住：
//   - 带标记的那份**被删**；
//   - 上游那份（不带标记）**一个字都不动**（删了它才是真出事）；
//   - 报错里出现的模块外路径、不存在的文件都不碰。
func TestRemoveGapFillersDeletesOnlyMarkedFiles(t *testing.T) {
	root := writeModuleFile(t, "internal/reward/bundled.go",
		"package reward\n\n// 判据标记：gap-filler\n\nfunc BundledScripts() any { return nil }\n")
	upstream := filepath.Join(root, "internal", "reward", "reward.go")
	if err := os.WriteFile(upstream, []byte("package reward\n\nfunc BundledScripts() any { return nil }\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	out := "# dfolan/internal/reward\n" +
		"internal\\reward\\reward.go:35:6: BundledScripts redeclared in this block\n" +
		"\tinternal\\reward\\bundled.go:20:6: other declaration of BundledScripts\n" +
		"..\\outside\\evil.go:1:1: BundledScripts redeclared in this block\n"

	removed, err := RemoveGapFillers(root, out)
	if err != nil {
		t.Fatalf("撤掉补齐件失败：%v", err)
	}
	if len(removed) != 1 || removed[0] != "internal/reward/bundled.go" {
		t.Fatalf("应当只删掉那一份带标记的补齐件，实际：%v", removed)
	}
	if _, statErr := os.Stat(filepath.Join(root, "internal", "reward", "bundled.go")); statErr == nil {
		t.Error("带 gap-filler 标记的补齐件应当被删掉")
	}
	if _, statErr := os.Stat(upstream); statErr != nil {
		t.Errorf("上游那份（不带标记）绝不能被删：%v", statErr)
	}
}

// RemoveGapFillers：没有命中时是彻底的空操作（不删任何东西、也不报错）。
func TestRemoveGapFillersNoHitIsNoop(t *testing.T) {
	root := writeModuleFile(t, "cmd/wireprobe/main.go", "package main\n")
	removed, err := RemoveGapFillers(root, "cmd/wireprobe/main.go:1:1: undefined: f\n")
	if err != nil || len(removed) != 0 {
		t.Fatalf("非重复定义的失败不该删任何东西，实际 removed=%v err=%v", removed, err)
	}
	if _, statErr := os.Stat(filepath.Join(root, "cmd", "wireprobe", "main.go")); statErr != nil {
		t.Errorf("什么都不该删：%v", statErr)
	}
}

// 反过来的那一种（2026-10-06 16:01 真机）：go 报的头一行点的是**上游文件**，
// 本地补齐件只出现在缩进的 "other declaration" 那一行。
//
// 这份 out 是业主那份整合包（D:\115US）里真编出来的原文：上游把 reward.BundledScripts
// 发在 internal/reward/reward.go 里，而我补的是 internal/reward/bundled.go，于是报错
// 头一行是 reward.go。当时诊断没命中，玩家看到的只有那句"原因在上方 [go] 日志行里" ——
// 这条用例就是为了让那种漏判不能再发生：判据必须两边都认。
func TestDiagnoseRedeclareFindsGapFillerOnOtherDeclarationLine(t *testing.T) {
	root := writeModuleFile(t, "internal/reward/bundled.go",
		"package reward\n\n// 判据标记：gap-filler\n\nfunc BundledScripts() any { return nil }\n")
	// 上游那份（不带标记）也放进同一个假模块根，模拟"两份都在"的真实形状。
	upstream := filepath.Join(root, "internal", "reward", "reward.go")
	if err := os.WriteFile(upstream, []byte("package reward\n\nfunc BundledScripts() any { return nil }\n"), 0o644); err != nil {
		t.Fatal(err)
	}

	out := "# dfolan/internal/reward\n" +
		"internal\\reward\\reward.go:35:6: BundledScripts redeclared in this block\n" +
		"\tinternal\\reward\\bundled.go:20:6: other declaration of BundledScripts\n"

	hint := diagnoseRedeclare(root, out)
	if hint == "" {
		t.Fatal("补齐件只出现在 other declaration 行时也必须认出来（真机 16:01 那次就是漏在这里）")
	}
	if !strings.Contains(hint, "internal/reward/bundled.go") {
		t.Fatalf("处置必须点名补齐件本身：%s", hint)
	}
	if !strings.Contains(hint, "BundledScripts") {
		t.Fatalf("处置要带上被重复的符号名：%s", hint)
	}
	// 上游那份绝不能被列进"删掉它"的清单 —— 删了它才是真出事。
	if strings.Contains(hint, "reward/reward.go（它补的是") {
		t.Fatalf("不该把上游文件也写成补齐件：%s", hint)
	}
}
