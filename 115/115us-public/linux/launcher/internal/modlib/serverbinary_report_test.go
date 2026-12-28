package modlib

// serverbinary_report_test.go —— 「装了服务端层的 mod，但当前服务端程序里没有它」这条结论。
//
// 业主要的是把它接进**安装路径**：安装成功不等于在跑，而这句话从前只在 MOD 列表那一列里出现，
// 安装回报只留一句通用提醒。于是同一件事有两种读法，玩家带着"装上了"的印象点开始游戏，
// 撞上的却是服务端的 fail-closed 退出（mod 声明与注册不一致）。
//
// 这里钉四件事：
//   - 程序里搜不到 id ⇒ 报成缺口（missing），并且给出判据原话；
//   - 程序里搜得到 ⇒ 报成在场（present），不许有缺口；
//   - **不含服务端 Go 钩子的行根本不进这份结论**（纯 Lua 规则的 mod 不在二进制里是常态，
//     报成缺口就是假警报）；
//   - 判不了的时候说"判不了"（没有启动器根、库里找不到这一行），不许把没报警写成已确认。
//
// 夹具沿用 serverstale_test.go 那三件套（含钩子 / 纯脚本 / 没装），判据也是同一份：
// 用例红的地方就是两处口径分叉的地方。

import (
	"os"
	"strings"
	"testing"
	"time"
)

func (f staleFixture) store(t *testing.T) *Store {
	t.Helper()
	s, err := New(f.lib, f.client, f.root)
	if err != nil {
		t.Fatal(err)
	}
	return s
}

func reportOf(t *testing.T, f staleFixture, ids ...string) ServerBinaryReport {
	t.Helper()
	rep, err := f.store(t).ReportServerBinary(ids)
	if err != nil {
		t.Fatal(err)
	}
	return rep
}

func checkByVerdict(rep ServerBinaryReport, id string) (ServerBinaryCheck, bool) {
	for _, c := range rep.Checks {
		if c.ID == id {
			return c, true
		}
	}
	return ServerBinaryCheck{}, false
}

// ---------------------------------------------------------------------------
// ① 程序里没有 ⇒ 缺口 + missing
// ---------------------------------------------------------------------------

func TestReportServerBinaryFlagsMissingMod(t *testing.T) {
	f := newStaleFixture(t)
	writeServerBinary(t, f.root, []byte("DFO 115us server binary, no mods bundled here\n"))

	rep := reportOf(t, f, "odyssey.hardcore", "plain.script")

	if len(rep.Gaps) != 1 || rep.Gaps[0].ID != "odyssey.hardcore" {
		t.Fatalf("只应报出含 Go 钩子且程序里搜不到的那一项：%+v", rep.Gaps)
	}
	if rep.Gaps[0].Key == "" || rep.Gaps[0].Name == "" {
		t.Errorf("缺口要带上库内路径与显示名（界面点「立即编译」要用键定位这一行）：%+v", rep.Gaps[0])
	}
	if !strings.Contains(rep.Gaps[0].Note, "当前不生效") {
		t.Errorf("缺口的 Note 要用判据原话（界面不自己编）：%q", rep.Gaps[0].Note)
	}
	if c, ok := checkByVerdict(rep, "odyssey.hardcore"); !ok || c.Verdict != CheckMissing {
		t.Errorf("odyssey.hardcore 应报 missing：%+v", c)
	}
	// 纯 Lua 规则脚本压根不在编译范围内：库里这一行没有 Go 钩子 ⇒ 判不了，不能默认在场。
	if c, ok := checkByVerdict(rep, "plain.script"); !ok || c.Verdict != CheckUnknown {
		t.Errorf("plain.script 不含服务端 Go 钩子，应报 unknown 而不是 present：%+v ok=%v", c, ok)
	}
}

// ---------------------------------------------------------------------------
// ② 程序里有 ⇒ present，且没有缺口
// ---------------------------------------------------------------------------

func TestReportServerBinaryConfirmsPresentMod(t *testing.T) {
	f := newStaleFixture(t)
	writeServerBinary(t, f.root, []byte("server binary with \x00modID = \"odyssey.hardcore\"\x00\n"))

	rep := reportOf(t, f, "odyssey.hardcore")
	if len(rep.Gaps) != 0 {
		t.Fatalf("程序里搜得到 id 就不许报缺口：%+v", rep.Gaps)
	}
	c, ok := checkByVerdict(rep, "odyssey.hardcore")
	if !ok || c.Verdict != CheckPresent {
		t.Fatalf("应报 present：%+v ok=%v", c, ok)
	}
}

// ---------------------------------------------------------------------------
// ③ ids 传空 ⇒ 判全部"已装 + 含钩子"的行（起前闸门就是这么调的）
// ---------------------------------------------------------------------------

func TestReportServerBinaryWithoutIDsCoversAllHookedRows(t *testing.T) {
	f := newStaleFixture(t)
	writeServerBinary(t, f.root, []byte("no mods here\n"))

	rep := reportOf(t, f)
	// 夹具里已装且含钩子的只有 odyssey.hardcore：never.installed 没装、plain.script 不含钩子。
	if len(rep.Gaps) != 1 || rep.Gaps[0].ID != "odyssey.hardcore" {
		t.Fatalf("空 ids 应判全部已装的含钩子行：%+v", rep.Gaps)
	}
	if len(rep.Checks) != 1 {
		t.Fatalf("没请求具体 id 时不该混进 unknown 条目：%+v", rep.Checks)
	}
}

// ---------------------------------------------------------------------------
// ④ 判不了 ⇒ unknown（不许读成"程序里有"）
// ---------------------------------------------------------------------------

func TestReportServerBinaryWithoutLauncherRootIsUnknown(t *testing.T) {
	f := newStaleFixture(t)
	writeServerBinary(t, f.root, []byte("no mods here\n"))
	s, err := New(f.lib, f.client, "")
	if err != nil {
		t.Fatal(err)
	}
	rep, err := s.ReportServerBinary([]string{"odyssey.hardcore"})
	if err != nil {
		t.Fatal(err)
	}
	if len(rep.Gaps) != 0 {
		t.Errorf("没有启动器根时无从定位程序，不该报缺口：%+v", rep.Gaps)
	}
	c, ok := checkByVerdict(rep, "odyssey.hardcore")
	if !ok || c.Verdict != CheckUnknown || !strings.Contains(c.Note, "启动器根") {
		t.Fatalf("这种情况必须说\"判不了\"：%+v ok=%v", c, ok)
	}
}

func TestReportServerBinaryUnknownForIDNotInLibrary(t *testing.T) {
	f := newStaleFixture(t)
	writeServerBinary(t, f.root, []byte("no mods here\n"))

	rep := reportOf(t, f, "not.in.library")
	if len(rep.Gaps) != 0 {
		t.Fatalf("库里找不到这一行时不该凭空报缺口：%+v", rep.Gaps)
	}
	c, ok := checkByVerdict(rep, "not.in.library")
	if !ok || c.Verdict != CheckUnknown {
		t.Fatalf("库里找不到这一行 = 没判成，要留痕而不是当作在场：%+v ok=%v", c, ok)
	}
}

// ---------------------------------------------------------------------------
// ⑤ 安装回报里那句话（attachCompileGaps）
// ---------------------------------------------------------------------------

func TestAttachCompileGapsWritesFactIntoInstallResult(t *testing.T) {
	f := newStaleFixture(t)
	writeServerBinary(t, f.root, []byte("no mods here\n"))

	res := &OpResult{Action: "install", Summary: "安装完成：成功 1 个，失败 0 个",
		Steps: []OpStep{{Key: "odyssey.hardcore", ID: "odyssey.hardcore", OK: true, NeedsRebuild: true}}}
	f.store(t).attachCompileGaps(res)

	if res.ServerBinary == nil {
		t.Fatal("安装回报必须带上\"程序里到底有没有\"这份结论")
	}
	if len(res.ServerBinary.Gaps) != 1 {
		t.Fatalf("应报出这一项缺口：%+v", res.ServerBinary.Gaps)
	}
	joined := strings.Join(res.Notes, "\n")
	if !strings.Contains(joined, "当前服务端程序里没有 odyssey.hardcore") {
		t.Errorf("Notes 里要有那句事实：%q", joined)
	}
	if !strings.Contains(joined, "mod 声明与注册不一致") {
		t.Errorf("Notes 要把后果说清（点开始游戏会撞上服务端 fail-closed 退出）：%q", joined)
	}
}

func TestAttachCompileGapsNothingToJudgeStaysQuiet(t *testing.T) {
	f := newStaleFixture(t)
	writeServerBinary(t, f.root, []byte("no mods here\n"))

	res := &OpResult{Action: "install", Steps: []OpStep{{Key: "gone", ID: "", OK: false}}}
	f.store(t).attachCompileGaps(res)
	if res.ServerBinary != nil || len(res.Notes) != 0 {
		t.Fatalf("这一批一个都没装上时不该凭空造出结论：%+v notes=%v", res.ServerBinary, res.Notes)
	}
}

func TestGapSummaryCountsEveryMissingItem(t *testing.T) {
	gaps := []CompileGap{{ID: "a.b"}, {ID: "c.d"}}
	got := GapSummary(gaps)
	if !strings.Contains(got, "这 2 项") || !strings.Contains(got, "a.b、c.d") {
		t.Errorf("多项缺口要把每一项都列出来（漏一项就是让玩家去查第二次）：%q", got)
	}
	if GapSummary(nil) != "" {
		t.Error("没有缺口时不该造句子")
	}
}

// 时间戳判据那条也要能从结论里读出来：程序比 mod 源码旧 ⇒ 同样是缺口，但原话不同。
func TestReportServerBinaryFlagsStaleByTimestamp(t *testing.T) {
	f := newStaleFixture(t)
	p := writeServerBinary(t, f.root, []byte("server binary containing odyssey.hardcore\n"))
	old := time.Now().Add(-48 * time.Hour)
	if err := os.Chtimes(p, old, old); err != nil {
		t.Fatal(err)
	}
	writeServerModuleModSource(t, f.root, "odyssey.hardcore", time.Now())

	rep := reportOf(t, f, "odyssey.hardcore")
	if len(rep.Gaps) != 1 {
		t.Fatalf("程序比 mod 服务端源码还早 ⇒ 就是没编进去：%+v", rep.Gaps)
	}
	if !strings.Contains(rep.Gaps[0].Note, "服务端源码") {
		t.Errorf("Note 要指出参照物是哪一边：%q", rep.Gaps[0].Note)
	}
}
