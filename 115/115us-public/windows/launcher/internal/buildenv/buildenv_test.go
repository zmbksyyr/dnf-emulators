package buildenv

import (
	"bytes"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// TestStateJudgesPiecesIndependently：编译环境是**三件**东西，缺哪件都要如实报出来。
//
// 为什么必须逐件（2026-10-05 现场教训）：发布清单里每个包的 check 字段只认一个文件
// （go 包只认 tools/go/bin/go.exe），只看"能不能编"会把"依赖缓存被删了"这种可修复状态
// 混进"全都缺"里，玩家据此要重下 208 MB 的工具链 —— 而实际上只缺 63 MB 的依赖缓存。
func TestStateJudgesPiecesIndependently(t *testing.T) {
	root := t.TempDir()
	t.Setenv("DFO_TOOLS", "")

	ready, detail := State(root)
	if ready {
		t.Fatalf("空目录不该报告可编译：%s", detail)
	}
	for _, want := range []string{"Go 工具链", "依赖缓存", "服务端源码"} {
		if !strings.Contains(detail, want) {
			t.Errorf("缺件说明里应提到 %q：%s", want, detail)
		}
	}

	// 只补 Go 工具链：仍然是"不能编译"，但缺件说明要变。
	mkfile(t, GoExePath(root), "stub-go")
	ready, detail = State(root)
	if ready {
		t.Fatalf("只有 Go 时不该报告可编译：%s", detail)
	}
	if strings.Contains(detail, "Go 工具链") {
		t.Errorf("Go 已经在了，不该再报缺 Go：%s", detail)
	}
	if !strings.Contains(detail, "依赖缓存") || !strings.Contains(detail, "服务端源码") {
		t.Errorf("还缺的两件都要说：%s", detail)
	}

	// 再补依赖缓存与源码（go.mod）。
	if err := os.MkdirAll(ModCacheDir(root), 0o755); err != nil {
		t.Fatal(err)
	}
	mkfile(t, filepath.Join(ModuleDir(root), "go.mod"), "module dfolan\n")
	ready, detail = State(root)
	if !ready {
		t.Fatalf("三件齐备时应报告可编译：%s", detail)
	}
	if !strings.Contains(detail, "已就绪") {
		t.Errorf("齐备时也要给出一句可读说明：%s", detail)
	}
}

// TestStateRequiresGoModNotJustDir：源码目录存在但**没有 go.mod** 不算齐 ——
// 那多半是下载解压到一半，或玩家手工建的占位目录，编译必然失败在第一步。
func TestStateRequiresGoModNotJustDir(t *testing.T) {
	root := t.TempDir()
	t.Setenv("DFO_TOOLS", "")
	if err := os.MkdirAll(ModuleDir(root), 0o755); err != nil {
		t.Fatal(err)
	}
	ready, detail := State(root)
	if ready {
		t.Fatal("只有源码目录、没有 go.mod 时不该报告可编译")
	}
	if !strings.Contains(detail, "go.mod") {
		t.Errorf("缺件说明应点名 go.mod：%s", detail)
	}
}

// TestProbeEmptyRoot：空 root 一律报"什么都没有"，不能拼出相对路径去 stat 当前目录。
func TestProbeEmptyRoot(t *testing.T) {
	iv := Probe("")
	if iv.HaveGo || iv.HaveModCache || iv.HaveGoMod || iv.Ready() {
		t.Fatalf("空 root 应报告全缺：%+v", iv)
	}
	if got := iv.MissingText(); !strings.Contains(got, "Go 工具链") {
		t.Fatalf("空 root 也要能给出缺件说明：%s", got)
	}
}

// TestEstimateMatchesMissingPieces：空间预估按"缺什么"算。
//
// 数值口径（业主 2026-10-05 概数"下载 ≈97 MB / 常驻 ≈425 MB / 峰值再 +0.5~1 GB"，那是旧缓存时代的数；
// 同日依赖缓存扩到模块图全覆盖后重对一次，见 buildenv.go 常量的对账注释）：
// 下载 = 67+63+11 = 141 MB（mb() 的四舍五入，界面/命令行报的就是这个数，十进制口径是 ≈144 MB）；
// 常驻 = 208+347+23 = 578 MB（逐项常量之和；gopathDiskMB 的 347 是 2026-10-05 完整
// ensure+build 之后实测 tools/gopath 364,165,690 B，sourceDiskMB 的 23 是同一次实测
// server/work/dfo-lan 24,509,612 B（23.4 MiB）的 MiB 取整，详见 buildenv.go）。
func TestEstimateMatchesMissingPieces(t *testing.T) {
	root := t.TempDir()
	t.Setenv("DFO_TOOLS", "")

	download, disk, peak := Estimate(root)
	if download != 141 {
		t.Errorf("全缺时下载 = %d MB，期望 141 MB（67+63+11）", download)
	}
	if disk != 578 {
		t.Errorf("全缺时常驻 = %d MB，期望 578 MB（208+347+23）", disk)
	}
	if peak != 578+PeakExtraMB {
		t.Errorf("峰值 = %d MB，期望常驻 %d + %d", peak, disk, PeakExtraMB)
	}

	// 补上 Go：只该算依赖缓存 + 源码。
	mkfile(t, GoExePath(root), "stub-go")
	download, disk, _ = Estimate(root)
	if download != 74 || disk != 370 {
		t.Errorf("缺依赖缓存+源码时 = %d/%d MB，期望 74/370", download, disk)
	}

	// 全部齐备：不下载、不占新空间，但编译仍要构建缓存。
	if err := os.MkdirAll(ModCacheDir(root), 0o755); err != nil {
		t.Fatal(err)
	}
	mkfile(t, filepath.Join(ModuleDir(root), "go.mod"), "module dfolan\n")
	download, disk, peak = Estimate(root)
	if download != 0 || disk != 0 {
		t.Errorf("齐备时不该还要下载/占空间：%d/%d", download, disk)
	}
	if peak != PeakExtraMB {
		t.Errorf("齐备时峰值 = %d MB，期望只剩构建缓存 %d MB", peak, PeakExtraMB)
	}
}

// TestExplainTextIsActionable：给界面/命令行看的这句话必须能回答"要下多少、下一步做什么"。
func TestExplainTextIsActionable(t *testing.T) {
	root := t.TempDir()
	t.Setenv("DFO_TOOLS", "")
	sp := Explain(root)
	if sp.Ready {
		t.Fatal("空目录不该报告 ready")
	}
	for _, want := range []string{"141 MB", "578 MB", GoPackage, GopathPackage, SourcePackage} {
		if !strings.Contains(sp.Text, want) {
			t.Errorf("提示里应包含 %q：%s", want, sp.Text)
		}
	}
	mkfile(t, GoExePath(root), "stub-go")
	if err := os.MkdirAll(ModCacheDir(root), 0o755); err != nil {
		t.Fatal(err)
	}
	mkfile(t, filepath.Join(ModuleDir(root), "go.mod"), "module dfolan\n")
	sp = Explain(root)
	if !sp.Ready || !strings.Contains(sp.Text, "已就绪") {
		t.Errorf("齐备时应给出一句'已就绪'：%+v", sp)
	}
}

// TestParseStage：阶段名的归一化（命令行与 IPC 共用同一套名字）。
func TestParseStage(t *testing.T) {
	for _, item := range []struct {
		in   string
		want Stage
		ok   bool
	}{
		{"", StageBuild, true}, // 不给取值 = 就是想编
		{"build", StageBuild, true},
		{" ensure ", StageEnsure, true},
		{"ESTIMATE", StageEstimate, true},
		{"compile", "", false},
	} {
		got, ok := ParseStage(item.in)
		if ok != item.ok || got != item.want {
			t.Errorf("ParseStage(%q) = (%q,%v)，期望 (%q,%v)", item.in, got, ok, item.want, item.ok)
		}
	}
}

// TestRunCLIStagesAndExitCodes：命令行三个阶段的退出码（0 成功 / 1 失败 / 2 用法错误）。
func TestRunCLIStagesAndExitCodes(t *testing.T) {
	root := t.TempDir()
	t.Setenv("DFO_TOOLS", "")

	var out bytes.Buffer
	if code := RunCLI(nil, root, "estimate", nil, &out); code != 0 {
		t.Fatalf("estimate 应当成功，退出码 %d：%s", code, out.String())
	}
	if !strings.Contains(out.String(), "141 MB") {
		t.Errorf("estimate 输出应含空间预估：%s", out.String())
	}

	out.Reset()
	if code := RunCLI(nil, root, "compile", nil, &out); code != 2 {
		t.Fatalf("未知阶段应返回 2，实际 %d：%s", code, out.String())
	}
	if !strings.Contains(out.String(), StageList()) {
		t.Errorf("用法错误要把可选值列出来：%s", out.String())
	}

	out.Reset()
	if code := RunCLI(nil, "", "build", nil, &out); code != 1 {
		t.Fatalf("找不到整合包目录应返回 1，实际 %d：%s", code, out.String())
	}
	if !strings.Contains(out.String(), "整合包目录") {
		t.Errorf("报错要说清缺什么：%s", out.String())
	}
}

func mkfile(t *testing.T, path, content string) {
	t.Helper()
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, []byte(content), 0o644); err != nil {
		t.Fatal(err)
	}
}
