package serverbuild

import (
	"context"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
)

// 端到端跑一遍真 Build：本地补齐件与上游文件撞了同名符号时，**返回的错误里必须带上那句
// "删掉它再编一次"**，而不是只有 go 的原文。
//
// 为什么单独立一条（2026-10-06 真机）：diagnoseRedeclare 的三条用例喂的是**手抄的字符串**，
// 而真机那次漏判恰恰不在解析上 —— go 把上游文件报在头一行、补齐件只出现在缩进的
// other declaration 行，判据当时只看头一行，于是整句处置没出，玩家看到的只有
// 「原因在上方 [go] 日志行里」。解析对了但**接线**（Build 里那一步有没有把输出交出去、
// 交出去的形状对不对）没有任何一条用例守着。这条用例补的就是那段：造一个真会 redeclared
// 的假模块，让真的 go build 失败，再断言错误文本。
func TestBuildAppendsGapFillerHintOnRedeclare(t *testing.T) {
	if _, err := exec.LookPath("go"); err != nil {
		// 这条用例要真跑一次 go build（假模块只依赖标准库，不必联网）。
		// 跑不了就**不许静默跳过**：直接说明原因，免得它变成一条"永远绿"的假守门。
		t.Fatalf("PATH 上找不到 Go 工具链，这条端到端用例跑不了：%v", err)
	}

	root := t.TempDir()
	mod := ModuleDir(root)
	pkg := filepath.Join(mod, "cmd", "wireprobe")
	if err := os.MkdirAll(pkg, 0o755); err != nil {
		t.Fatal(err)
	}
	write := func(rel, body string) {
		t.Helper()
		full := filepath.Join(mod, filepath.FromSlash(rel))
		if err := os.MkdirAll(filepath.Dir(full), 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(full, []byte(body), 0o644); err != nil {
			t.Fatal(err)
		}
	}
	write("go.mod", "module dfolan\n\ngo 1.22\n")
	// "上游"那份：不带标记。名字刻意排在 gapfiller.go 之前，复刻真机那一次的形状
	// （go 报的是它先看到的那一份，头一行于是点的是这个文件）。
	write("cmd/wireprobe/aupstream.go", "package main\n\nfunc dupSym() {}\n\nfunc main() { dupSym() }\n")
	// 本地补齐件：文件头自报 gap-filler。
	write("cmd/wireprobe/zzgapfiller.go", "package main\n\n// 判据标记：gap-filler\n\nfunc dupSym() {}\n")

	_, err := Build(context.Background(), root, nil)
	if err == nil {
		t.Fatal("两份同名符号本该编译失败")
	}
	msg := err.Error()
	if !strings.Contains(msg, "go build 失败") {
		t.Fatalf("错误要带上 go 的失败本身：%s", msg)
	}
	if !strings.Contains(msg, "本地补齐件") {
		t.Fatalf("错误里必须带上一句可行动的处置（真机那次就是漏在这里）：%s", msg)
	}
	if !strings.Contains(filepath.ToSlash(msg), "cmd/wireprobe/zzgapfiller.go") {
		t.Fatalf("处置必须点名补齐件文件：%s", msg)
	}
	if !strings.Contains(msg, "dupSym") {
		t.Fatalf("处置要带上重复的符号名：%s", msg)
	}
	// 反向：上游那份绝不能出现在"删掉它"的清单里。
	if strings.Contains(msg, "aupstream.go（它补的是") {
		t.Fatalf("不该把上游文件写成补齐件：%s", msg)
	}
}
