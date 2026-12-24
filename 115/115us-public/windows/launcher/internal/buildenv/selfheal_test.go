// selfheal_test.go —— 「编译失败 → 删掉该退场的文件 → 自动重编一次」这条链的必测场景。
//
// 业主 2026-10-06：「针对编译失败增加删除错误文件的自我修复能力」。
// 这里用替身编译器（见 build_test.go 的 TestMain）把整条链跑通，**不起真编译器**：
//
//	第一次编译失败（替身按 fakeGoFailOnceEnv 只失败一次）→ 自修复删掉半成品残骸与本地补齐件
//	→ 调用方自动重编一次 → 这次编过。
package buildenv

import (
	"context"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"dfolauncher/internal/logbus"
)

// TestBuildSelfHealsThenRetriesOnce：编译失败 → 自修复（残骸 + 本地补齐件）→ 自动重编一次成功。
func TestBuildSelfHealsThenRetriesOnce(t *testing.T) {
	root := fakeCompilerRoot(t)

	// ① 上一次编译留下的半成品残骸（受管目录里的 *.building / *.part）。
	residue := filepath.Join(ModuleDir(root), "bin", "wireprobe-pvf.exe.building")
	mkfile(t, residue, "half-written")
	// ② 回滚锚点：自修复**绝不许动**它（盘上那份程序还在用）。
	anchor := filepath.Join(ModuleDir(root), "bin", "wireprobe-pvf.exe.previous-20261006-010101")
	mkfile(t, anchor, "last-good-program")
	// ③ 本地补齐件：go 报"重复定义"，被点名的文件自己带 gap-filler 标记。
	gap := filepath.Join(ModuleDir(root), "cmd", "wireprobe", "listen_group.go")
	mkfile(t, gap, "package main\n\n// 判据标记：gap-filler\n\nfunc openGameListeners() error { return nil }\n")

	// 替身编译器：第一次编 ./cmd/wireprobe 失败（并吐出形如 go 的重复定义报错），之后放行。
	t.Setenv(fakeGoFailEnv, "./cmd/wireprobe")
	t.Setenv(fakeGoFailOnceEnv, filepath.Join(t.TempDir(), "failed-once"))
	t.Setenv(fakeGoSayEnv,
		`cmd/wireprobe/listen_group.go:3:6: openGameListeners redeclared in this block\n`+
			`\tcmd/wireprobe/listen.go:59:6: other declaration of openGameListeners`)

	log := logbus.New(500)
	defer log.Close()
	res, err := Build(context.Background(), root, log)
	if err != nil {
		t.Fatalf("自修复之后应当编得过（不该把这次失败交回玩家）：%v", err)
	}
	if res.ServerBytes <= 0 || res.CLIBytes <= 0 {
		t.Fatalf("重编之后两个产物都必须就位：%+v", res)
	}

	// 三次编译器调用 = 失败一次 + 重编的服务端程序 + 重编的编排 CLI。
	lines := readLines(t, os.Getenv(fakeGoLogEnv))
	if len(lines) != 3 {
		t.Fatalf("应当只重编一次（1 次失败 + 2 次成功），实际 %d 次调用：%v", len(lines), lines)
	}
	if _, err := os.Stat(residue); !os.IsNotExist(err) {
		t.Error("编译残骸（*.building）应当被清掉，否则下一次编译还会被它绊住")
	}
	if _, err := os.Stat(gap); !os.IsNotExist(err) {
		t.Error("带 gap-filler 标记的本地补齐件应当被撤掉（上游已经把定义发下来了）")
	}
	if _, err := os.Stat(anchor); err != nil {
		t.Errorf("回滚锚点（*.previous-<时间戳>）绝不能被自修复删掉：%v", err)
	}

	// 日志必须说清"删了什么、为什么要删、重编了"——放行不等于假装没发生。
	joined := logText(log)
	for _, want := range []string{"自修复", "已撤掉", "重编"} {
		if !strings.Contains(joined, want) {
			t.Errorf("日志里应留下 %q 这一环（玩家与排查者据此看懂发生了什么）：\n%s", want, joined)
		}
	}
}

// TestBuildDoesNotRetryWhenNothingToHeal：盘上没有任何该退场的文件 ⇒ **不许**白编第二次。
//
// 为什么这条同样重要：重编一次在大整合包里是几分钟。判据是"盘真的变了没有"，
// 不是"失败了就再来一遍"。
func TestBuildDoesNotRetryWhenNothingToHeal(t *testing.T) {
	root := fakeCompilerRoot(t)
	t.Setenv(fakeGoFailEnv, "./cmd/wireprobe")
	log := logbus.New(500)
	defer log.Close()

	_, err := Build(context.Background(), root, log)
	if err == nil {
		t.Fatal("编不过时必须报错")
	}
	if !strings.Contains(err.Error(), "编译服务端程序失败") {
		t.Errorf("报错应点明失败的是哪一步：%v", err)
	}
	lines := readLines(t, os.Getenv(fakeGoLogEnv))
	if len(lines) != 1 {
		t.Fatalf("没有该退场的文件时不许重编（编译器只该被调 1 次），实际 %d 次：%v", len(lines), lines)
	}
	if !strings.Contains(err.Error(), "[go]") {
		t.Errorf("报错应指向编译器输出所在（[go] 日志行）：%v", err)
	}
}

// logText 把日志总线里的行拼起来（断言"玩家看得到什么"）。
func logText(log *logbus.Bus) string {
	var b strings.Builder
	for _, line := range log.Snapshot() {
		b.WriteString(line.Text)
		b.WriteByte('\n')
	}
	return b.String()
}
