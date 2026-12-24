// embedded_release_test.go —— 「configs/** 与网关探针文件内置在 exe 里」这条新口径的回归防线。
//
// 2026-10-05 业主原话：「你就不能把这两个东西打包进 exe 吗？」
// 要守住三件事：
//
//	① 空包根（只有一个 exe）时，configs/** 与 cmd/wireprobe/testdata/** 由内置内容就地释放，
//	   因此 server-configs 包**不再是首次启动的必需品**；
//	② 已存在且被改过的文件绝不被覆盖（玩家/我们改过的 configs 不能被抹掉）；
//	③ 网关探针文件必须看**盘上**有没有：网关是子进程，读不到启动器里的 embed ——
//	   只看"内置里有"会让判断退回 2026-10-05 那次现场（网关起来即退出）。
package prebuilt

import (
	"context"
	"io/fs"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"dfolauncher/internal/embedded"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/resources"
	"dfolauncher/internal/toolchain"
)

// embeddedConfigRel 是内嵌 configs 里的一份文件（包根相对路径），用于"就地释放"断言。
const embeddedConfigRel = "server/work/dfo-lan/configs/pvf-default.json"

// embeddedConfigEmbedRel 是同一份文件在**内嵌树**里的路径（= 发布包 target 相对形式）。
const embeddedConfigEmbedRel = "work/dfo-lan/configs/pvf-default.json"

// embeddedTestdataRel 是内嵌的网关探针文件目录（包根相对路径）。
const embeddedTestdataRel = "server/work/dfo-lan/cmd/wireprobe/testdata"

// ProgramPresent 的替身：只落服务端程序与编排 CLI（等价于 server-bin 包解出来的东西）。
func installProgramAndCLI(t *testing.T, root string) {
	t.Helper()
	for _, rel := range []string{
		"server/work/dfo-lan/bin/wireprobe-pvf.exe",
		"server/work/dfo-lan/bin/dfolauncher.exe",
	} {
		p := filepath.Join(root, filepath.FromSlash(rel))
		if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(p, []byte("MZ fake program"), 0o644); err != nil {
			t.Fatal(err)
		}
	}
}

// releaseInto 按生产路径释放内置内容（落到 <包根>\server\ 下，与 Ensure 的第一步同一入口）。
func releaseInto(t *testing.T, root string) {
	t.Helper()
	releaseEmbeddedInto(root, logbus.New(20))
}

// stubResources 把"受管资源校验"的两处网络入口换成替身：源指纹固定 + 取包绝不真下载。
//
// 为什么必须换：受管资源校验会问一次发布清单（线上默认源 + 备用源），单测里那是两次真实
// 网络请求（几十秒、还会因网络抖动红）。资源替换本身的用例在 internal/resources 里（那才是
// 可单测的地方），这里只需要保证"校验这一步不干扰 prebuilt 的判定与文案"。
func stubResources(t *testing.T) {
	t.Helper()
	restore := resources.StubForTest(
		func(context.Context, string) (string, error) { return "prebuilt-test-src-fp", nil },
		func(context.Context, string, string, []string, *logbus.Bus, func(string, int64, int64)) (toolchain.Outcome, []toolchain.Package, error) {
			// 返回空包集：等价于"发布清单里没有受管包"，资源校验不做任何替换。
			return toolchain.Outcome{}, nil, nil
		}, true)
	t.Cleanup(restore)
}

// ① 空包根：内置内容就地释放；configs 与探针文件**不靠下载**就位。
func TestEmbeddedReleaseProvidesConfigsWithoutDownload(t *testing.T) {
	root := t.TempDir()
	stubResources(t)
	writePoisonedGoToolchain(t, root)
	useCLIProbe(t)

	// 替身取包：只落 server-bin 里的程序与 CLI（真实 server-bin 里还有探针文件，
	// 而 configs 由内置内容提供 —— server-configs 在真实空包根上已不再是必需品）。
	calls := stubInstall(t, func(root string, _ bool) (toolchain.Outcome, error) {
		installProgramAndCLI(t, root)
		return toolchain.Outcome{Installed: true}, nil
	})

	log := logbus.New(80)
	ready, _, err := Ensure(root, log, Hooks{}, "单测：内置释放")
	if err != nil {
		t.Fatalf("空包根上应当能靠内置内容 + server-bin 齐备：%v\n日志：\n%s", err, logText(log))
	}
	if !ready {
		t.Fatalf("齐备后 ready 应为 true，日志：\n%s", logText(log))
	}
	if len(*calls) != 1 {
		t.Fatalf("应当只取一次包，实际 %d 次", len(*calls))
	}
	// 内置内容确实落到了包根（逐类抽查：配置文件 + 探针文件 + 探针目录）。
	for _, rel := range []string{
		embeddedConfigRel,
		embeddedTestdataRel + "/select-world-probe.json",
		embeddedTestdataRel + "/town-entry-probe.json",
		embeddedTestdataRel + "/select-parser-probe.json",
	} {
		if !isFile(filepath.Join(root, filepath.FromSlash(rel))) {
			t.Errorf("内置内容应释放到 %s", rel)
		}
	}
	// 释放必须与内嵌内容逐字节一致（不是空文件、也不是被截断）。
	same, err := filesEqual(filepath.Join(root, filepath.FromSlash(embeddedConfigRel)), embeddedConfigEmbedRel)
	if err != nil {
		t.Fatal(err)
	}
	if !same {
		t.Errorf("释放出来的 %s 与内置内容不一致", embeddedConfigRel)
	}
	text := logText(log)
	if !strings.Contains(text, "已就地释放内置服务端配置与网关探针文件") {
		t.Errorf("日志里应当写明就地释放了多少个文件，实际：\n%s", text)
	}
}

// ② 已存在且被改过的 configs 绝不被覆盖：内容与 mtime 都不变，且日志里有那行提示。
func TestEmbeddedReleaseKeepsPlayerEditedConfig(t *testing.T) {
	root := t.TempDir()
	stubResources(t)
	useCLIProbe(t)
	installProgramAndCLI(t, root)
	releaseInto(t, root)
	custom := []byte("{\"binary\":\"bin/wireprobe-pvf.exe\",\"environment\":{}}\n")
	target := filepath.Join(root, filepath.FromSlash(embeddedConfigRel))
	if err := os.WriteFile(target, custom, 0o644); err != nil {
		t.Fatal(err)
	}
	before, err := os.Stat(target)
	if err != nil {
		t.Fatal(err)
	}
	stubInstall(t, func(string, bool) (toolchain.Outcome, error) {
		t.Fatal("套件已在盘上，不该再取包")
		return toolchain.Outcome{}, nil
	})

	log := logbus.New(80)
	if _, _, err := Ensure(root, log, Hooks{}, "单测：不覆盖"); err != nil {
		t.Fatalf("不该报错：%v", err)
	}
	data, err := os.ReadFile(target)
	if err != nil {
		t.Fatal(err)
	}
	if string(data) != string(custom) {
		t.Fatalf("被改过的配置必须原样保留，实际：%s", data)
	}
	after, err := os.Stat(target)
	if err != nil {
		t.Fatal(err)
	}
	if !before.ModTime().Equal(after.ModTime()) {
		t.Errorf("绝不覆盖：mtime 被改了 %v → %v", before.ModTime(), after.ModTime())
	}
	if text := logText(log); !strings.Contains(text, "内置快照与服务端配置有 1 处不同") {
		t.Errorf("保持现有文件这件事要说，但只说一行汇总，实际：\n%s", text)
	}
}

// ②b "有 N 处不同"只占一行 info，不再逐文件刷屏（业主 2026-10-13 定口径）。
//
// 为什么单独钉这一条：内置快照冻在 exe 里、盘上那份跟着服务端源码一直走，两边必然反复分叉，
// 逐文件 warn 是一条**永远追不平**的告警 —— 它不会随某次修复消掉，只会随每次服务端更新变长，
// 并把真出事那条（释放失败、探针文件缺失）淹在噪音里。所以这里钉三件：
//   - 每份不同的文件都不再单独成行（明细走自检与 --release-embedded）；
//   - 汇总行是 info，不占 warn 的面板计数；
//   - 汇总行带上内置快照的来源提交，读日志的人分得出"该刷的是快照，不是我的配置"。
func TestEmbeddedReleaseKeptIsOneInfoLine(t *testing.T) {
	root := t.TempDir()
	stubResources(t)
	useCLIProbe(t)
	installProgramAndCLI(t, root)
	releaseInto(t, root)

	// 改掉两份内置释放出来的配置：kept 必须是 2，而日志只能多一行。
	targets := []string{
		embeddedConfigRel,
		"server/work/dfo-lan/configs/world-probe.json",
	}
	for _, rel := range targets {
		p := filepath.Join(root, filepath.FromSlash(rel))
		if err := os.WriteFile(p, []byte("{\"editedBy\":\"player\"}\n"), 0o644); err != nil {
			t.Fatal(err)
		}
	}
	stubInstall(t, func(string, bool) (toolchain.Outcome, error) {
		t.Fatal("套件已在盘上，不该再取包")
		return toolchain.Outcome{}, nil
	})

	log := logbus.New(200)
	if _, _, err := Ensure(root, log, Hooks{}, "单测：汇总一行"); err != nil {
		t.Fatalf("不该报错：%v\n日志：\n%s", err, logText(log))
	}
	var keptLines []logbus.Line
	for _, l := range log.Snapshot() {
		if strings.Contains(l.Text, "内置快照与服务端配置有") {
			keptLines = append(keptLines, l)
		}
		if strings.Contains(l.Text, "已存在且与内置版本不同") {
			t.Errorf("启动路径不该再逐文件报这份差异：%s", l.Text)
		}
	}
	if len(keptLines) != 1 {
		t.Fatalf("差异汇总应当恰好一行，实际 %d 行：%s", len(keptLines), logText(log))
	}
	if keptLines[0].Level != "info" {
		t.Errorf("汇总行不该占 warn 的额度，实际级别 %q：%s", keptLines[0].Level, keptLines[0].Text)
	}
	if !strings.Contains(keptLines[0].Text, "2 处不同") ||
		!strings.Contains(keptLines[0].Text, embedded.SourceBaseline) {
		t.Errorf("汇总行要点出数量与内置快照来源提交，实际：%s", keptLines[0].Text)
	}
	for _, rel := range targets {
		data, err := os.ReadFile(filepath.Join(root, filepath.FromSlash(rel)))
		if err != nil {
			t.Fatal(err)
		}
		if string(data) != "{\"editedBy\":\"player\"}\n" {
			t.Errorf("%s 被改了：汇总口径不等于可以覆盖", rel)
		}
	}
}

// ③ 网关探针文件必须看**盘上**：/网关是子进程，读不到启动器里的 embed。
//
// 判据故意依赖"盘上有没有目录"，所以下面用"清掉目录 → Ready 变假"来证明它不是被内置内容满足的。
func TestReadinessRequiresTestdataOnDisk(t *testing.T) {
	root := t.TempDir()
	stubResources(t)
	useCLIProbe(t)
	installProgramAndCLI(t, root)
	releaseInto(t, root)
	if !Probe(root, nil).Ready() {
		t.Fatalf("程序 + CLI + 内置释放后的 configs/探针文件应当齐备，实际缺：%s", Probe(root, nil).MissingText())
	}
	// 把探针目录删掉：内置内容还在（embedded.Has 仍为真），但盘上没了 → 必须重新判为不齐备。
	if err := os.RemoveAll(filepath.Join(root, filepath.FromSlash(embeddedTestdataRel))); err != nil {
		t.Fatal(err)
	}
	st := Probe(root, nil)
	if st.Testdata {
		t.Error("探针目录被删掉后 Testdata 仍为真：判据不能只看内置内容")
	}
	if st.Ready() {
		t.Error("盘上缺探针文件时不该判为齐备（2026-10-05 现场：网关起来即退出）")
	}
	if !strings.Contains(st.MissingText(), "网关探针文件") {
		t.Errorf("缺失说明里应当点明网关探针文件，实际：%s", st.MissingText())
	}
}

// filesEqual 比较"盘上某文件"与"内嵌某路径（embedded 根相对）"的内容。
func filesEqual(diskPath, embeddedRel string) (bool, error) {
	onDisk, err := os.ReadFile(diskPath)
	if err != nil {
		return false, err
	}
	inExe, err := fs.ReadFile(embedded.FS(), embeddedRel)
	if err != nil {
		return false, err
	}
	return string(onDisk) == string(inExe), nil
}
