// pairfix_test.go —— 「服务端程序 ⇄ 启动配置」配对修复**实体逻辑**的验收（2026-10-06 业主两条硬要求）。
//
// 业主原话：「我的要求是不要python，然后其他玩家更新启动器后可以正常使用」。
// 现场是：程序不认识 configs/pvf-default.json 里的键（Unknown profile key or invalid value:
// DFO_ATTUNEMENT_QUANTITY_MULTIPLIER）⇒ 会话编排直接 exit status 1。守卫能证明它、也能指出方向，
// 但"只拒绝 + 给处置说明"对普通玩家等于不能用 —— 这里的验收就是"玩家点一次「修复」就能玩上"：
//
//	mismatch + 发布源可用 ⇒ 换回错的那一半 + 时间戳备份 + 复核通过 + 允许启动，别的东西一个字节不动；
//	mismatch + 源不可达   ⇒ 大声失败 + **什么都不动**（没有半写文件、没有半份备份）；
//	本来就匹配           ⇒ 零网络、零写入（守卫先短路）；
//	只有一半不匹配       ⇒ 只取回那一半（按包名断言）；
//	两轮都修不好         ⇒ 大声失败 + 已换掉的文件都有备份（绝不假装成功）。
//
// ⚠ 这些用例覆盖的是**被叫到之后**的行为，一个字都没随业主决策改动（判据、备份、单飞、闸门、复核）。
// 变的是"谁来叫"：2026-10-06 业主决策「不需要（打开启动器时静默自愈），只需要在有问题的时候提示玩家，
// 然后给出修复或取消按钮即可」之后，只有玩家点「修复」（server.pairRepair）才会走到 EnsureMatching。
// 那条形状（启动只交决定、修复只在点「修复」之后、取消零动作）由 decision_test.go 与 guard_test.go 覆盖。
package pairfix

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"io/fs"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"dfolauncher/internal/check"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/resources"
	"dfolauncher/internal/toolchain"
)

const (
	profileRel = "server/work/dfo-lan/configs/pvf-default.json"
	programRel = "server/work/dfo-lan/bin/dfolauncher.exe"
	sourceRel  = "server/work/dfo-lan/internal/launcher/profile.go"
	backupDir  = "server/work/dfo-lan/runtime/config-backup"
	// fieldKey 是 2026-10-06 01:54 业主日志里点名的那个键。
	fieldKey = "DFO_ATTUNEMENT_QUANTITY_MULTIPLIER"
	// fieldFailure 是现场那一行（程序本人对这份配置的回答）。
	fieldFailure = "check: profile C:\\pack\\server\\work\\dfo-lan\\configs\\pvf-default.json: " +
		"Unknown profile key or invalid value: " + fieldKey + "\r\n"
	// acceptedOutput 是同一份程序**接受**这份配置时的报告（节选）。
	acceptedOutput = "Client dir: C:\\pack\\client\r\n" +
		"Profile:    C:\\pack\\server\\work\\dfo-lan\\configs\\pvf-default.json (18 environment entries)\r\n"
)

// fakeRelease 是"发布源"的替身：只发布点名的包，并记下每一轮被点名过哪些包。
type fakeRelease struct {
	// files 是包名 → 该包内的文件（zip 内相对路径 → 内容）。
	files map[string]map[string]string
	// asked 记录每一轮取包时被点名的包（"只取回那一半"的判据）。
	asked [][]string
	// err 非 nil = 源不可达 / 包取不到。
	err error
	// blocked 非 nil 时，取包前先等它（单飞用例用它把第一轮卡住）。
	blocked chan struct{}
}

var releasePackages = map[string]toolchain.Package{
	ServerBinPackage: {Name: ServerBinPackage, URL: "tools/tools-server-bin.zip", Size: 11,
		Target: "server", Check: "server/work/dfo-lan/bin/wireprobe-pvf.exe"},
	ConfigsPackage: {Name: ConfigsPackage, URL: "tools/tools-server-configs.zip", Size: 12,
		Target: "server/work/dfo-lan", Check: profileRel},
}

func (f *fakeRelease) sync(ctx context.Context, root, destRoot string, names []string, _ *logbus.Bus,
	_ func(string, int64, int64)) (toolchain.Outcome, []toolchain.Package, error) {
	f.asked = append(f.asked, append([]string(nil), names...))
	if f.blocked != nil {
		select {
		case <-f.blocked:
		case <-ctx.Done():
			return toolchain.Outcome{}, nil, ctx.Err()
		}
	}
	if f.err != nil {
		return toolchain.Outcome{}, nil, f.err
	}
	var selected []toolchain.Package
	for _, name := range names {
		p, ok := releasePackages[name]
		if !ok {
			continue
		}
		selected = append(selected, p)
		for rel, body := range f.files[name] {
			dst := filepath.Join(destRoot, filepath.FromSlash(p.Target), filepath.FromSlash(rel))
			if err := os.MkdirAll(filepath.Dir(dst), 0o755); err != nil {
				return toolchain.Outcome{}, nil, err
			}
			if err := os.WriteFile(dst, []byte(body), 0o644); err != nil {
				return toolchain.Outcome{}, nil, err
			}
		}
	}
	return toolchain.Outcome{Installed: true}, selected, nil
}

// probeModel 是"程序本人"的行为模型：它读配置里的键，也看自己是不是旧构建。
//
// 真程序的行为是"我这份构建认识哪些键"（compiled-in 的 profile 校验器），测试里用一个模型代替：
//
//	staleMarker 非空 ⇒ 盘上那份程序文件里有这个标记 ⇒ 它是旧构建 ⇒ 拒绝这份配置；
//	unknownKey  非空 ⇒ 配置里出现这个键就拒绝（模拟"配置比程序新"）；
//	两者都空         ⇒ 接受（这一对读得通）。
type probeModel struct {
	staleMarker string
	unknownKey  string
}

// fixture 是一次用例的现场：包根 + 发布源替身 + 程序模型。
type fixture struct {
	root    string
	release *fakeRelease
	model   probeModel
	probes  int
}

func (f *fixture) stubProbe(t *testing.T) {
	t.Helper()
	restore := check.StubProfileProbeForTest(func(exe string, args []string) (string, error) {
		f.probes++
		profile := args[len(args)-1]
		body, err := os.ReadFile(profile)
		if err != nil {
			// 读不到 = 无法判定 ⇒ 放行（与守卫的保守口径一致）。
			return "", err
		}
		if f.model.staleMarker != "" {
			program, perr := os.ReadFile(exe)
			if perr == nil && strings.Contains(string(program), f.model.staleMarker) {
				return fieldFailure, errors.New("exit status 1")
			}
		}
		if f.model.unknownKey != "" && strings.Contains(string(body), f.model.unknownKey) {
			return fieldFailure, errors.New("exit status 1")
		}
		return acceptedOutput, nil
	})
	t.Cleanup(restore)
}

// newFixture 造现场：
//
//	盘上：configs/pvf-default.json（含 DFO_ATTUNEMENT_QUANTITY_MULTIPLIER 的那一份）、
//	      bin/dfolauncher.exe（会话编排程序，模型说它认不认这些键）；
//	发布源：server-configs 给一份**干净的**配置、server-bin 给一份**新的**程序。
func newFixture(t *testing.T, model probeModel, release *fakeRelease) *fixture {
	t.Helper()
	f := &fixture{root: t.TempDir(), release: release, model: model}
	writeFile(t, f.root, profileRel, `{"binary":"bin/wireprobe-pvf.exe","environment":{"`+fieldKey+`":"5"}}`)
	writeFile(t, f.root, programRel, "MZ-STALE-ORCHESTRATOR")
	restore := resources.StubForTest(nil, release.sync, true)
	t.Cleanup(restore)
	f.stubProbe(t)
	return f
}

// cleanRelease 是"发布源上那一对是好的"：干净的配置 + 新的程序。
func cleanRelease() *fakeRelease {
	return &fakeRelease{files: map[string]map[string]string{
		ConfigsPackage: {"configs/pvf-default.json": `{"binary":"bin/wireprobe-pvf.exe","environment":{"DFO_SHOP_RELEASE":"1"}}`},
		ServerBinPackage: {
			"work/dfo-lan/bin/dfolauncher.exe":   "MZ-FRESH-ORCHESTRATOR",
			"work/dfo-lan/bin/wireprobe-pvf.exe": "MZ-FRESH-SERVER",
		},
	}}
}

func writeFile(t *testing.T, root, rel, body string) {
	t.Helper()
	p := filepath.Join(root, filepath.FromSlash(rel))
	if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(p, []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
}

// writeLedger 写一份受管资源账本：want 与盘上这份配置不一致 = "它被发布通道之外的东西改过"。
func writeLedger(t *testing.T, root, want string) {
	t.Helper()
	doc := `{"source":"x","local":"y","files":{"` + profileRel +
		`":{"size":1,"sha256":"` + want + `","want":"` + want + `"}}}`
	writeFile(t, root, ".launcher-resource-cache.json", doc)
}

func sha256Of(t *testing.T, root, rel string) string {
	t.Helper()
	raw, err := os.ReadFile(filepath.Join(root, filepath.FromSlash(rel)))
	if err != nil {
		t.Fatal(err)
	}
	sum := sha256.Sum256(raw)
	return hex.EncodeToString(sum[:])
}

// ---- 包根快照：证明"别的文件一个字节都没动" ----

type fileSnap struct {
	Sum   string
	Size  int64
	MTime int64
}

func snapTree(t *testing.T, root string) map[string]fileSnap {
	t.Helper()
	out := map[string]fileSnap{}
	if err := filepath.WalkDir(root, func(p string, d fs.DirEntry, err error) error {
		if err != nil || d.IsDir() {
			return err
		}
		rel, relErr := filepath.Rel(root, p)
		if relErr != nil {
			return relErr
		}
		info, statErr := d.Info()
		if statErr != nil {
			return statErr
		}
		raw, readErr := os.ReadFile(p)
		if readErr != nil {
			return readErr
		}
		sum := sha256.Sum256(raw)
		out[filepath.ToSlash(rel)] = fileSnap{Sum: hex.EncodeToString(sum[:]), Size: info.Size(), MTime: info.ModTime().UnixNano()}
		return nil
	}); err != nil {
		t.Fatalf("遍历包根失败：%v", err)
	}
	return out
}

// requireUntouched 断言这些路径之外的一切都逐字节没变（被替换的文件与备份自己排除在外）。
func requireUntouched(t *testing.T, before, after map[string]fileSnap, allow ...string) {
	t.Helper()
	skip := map[string]bool{}
	for _, rel := range allow {
		skip[rel] = true
	}
	for rel, b := range before {
		if skip[rel] {
			continue
		}
		a, ok := after[rel]
		if !ok {
			t.Errorf("文件被删了（配对修复只许动受管包里的文件与备份）：%s", rel)
			continue
		}
		if a != b {
			t.Errorf("文件被写了（配对修复只许动受管包里的文件与备份）：%s", rel)
		}
	}
	for rel := range after {
		if skip[rel] {
			continue
		}
		if _, ok := before[rel]; !ok {
			t.Errorf("多出了文件（配对修复只许动受管包里的文件与备份）：%s", rel)
		}
	}
}

// TestEnsureMatchingRepairsConfigHalfFromReleaseSource 是本次改动的主用例：
// 账本证明盘上这份配置被发布通道之外的东西改过（业主现场：账本期望 87c95923…/1709 B，
// 盘上 9c778427…/1960 B）⇒ 只按发布源取回 server-configs，复核通过，别的文件一个字节不动。
func TestEnsureMatchingRepairsConfigHalfFromReleaseSource(t *testing.T) {
	release := cleanRelease()
	f := newFixture(t, probeModel{unknownKey: fieldKey}, release)
	// 账本记的期望哈希与盘上这份不一致 ⇒ 方向判据是"配置那一半被改过"。
	writeLedger(t, f.root, strings.Repeat("ab", 32))

	before := snapTree(t, f.root)
	oldProfile, err := os.ReadFile(filepath.Join(f.root, filepath.FromSlash(profileRel)))
	if err != nil {
		t.Fatal(err)
	}
	ledgerBefore, err := os.ReadFile(filepath.Join(f.root, ".launcher-resource-cache.json"))
	if err != nil {
		t.Fatal(err)
	}

	log := logbus.New(80)
	step := 0
	if err := EnsureMatching(context.Background(), Options{
		Root: f.root, Log: log,
		Step: func(string) { step++ },
	}); err != nil {
		t.Fatalf("配对修复应当成功（业主口径：更新启动器后玩家要能正常玩）：%v", err)
	}

	// ① 只取回了 server-configs。
	if len(release.asked) != 1 || strings.Join(release.asked[0], ",") != ConfigsPackage {
		t.Fatalf("应当只取回 %s，实际 %v", ConfigsPackage, release.asked)
	}
	// ② 配置被换成发布版本；程序那一半没动。
	got, err := os.ReadFile(filepath.Join(f.root, filepath.FromSlash(profileRel)))
	if err != nil {
		t.Fatal(err)
	}
	if string(got) != release.files[ConfigsPackage]["configs/pvf-default.json"] {
		t.Fatalf("配置没有被换成发布版本：%q", string(got))
	}
	// ③ 时间戳备份存在、内容与旧文件逐字节一致（StubForTest 固定时间 2026-10-05 16:00:00）。
	backup := filepath.Join(f.root, filepath.FromSlash(backupDir), "pvf-default-20261005-160000.json")
	backupBody, err := os.ReadFile(backup)
	if err != nil {
		t.Fatalf("旧配置的备份不存在（业主口径：换之前先备份，路径要进日志与体检行）：%v", err)
	}
	if string(backupBody) != string(oldProfile) {
		t.Fatalf("备份必须与旧文件逐字节一致：\n旧 %q\n备 %q", string(oldProfile), string(backupBody))
	}
	// ④ 账本一个字节都没动（只核了一个包的结论不许冒充"整套已核"）。
	ledgerAfter, err := os.ReadFile(filepath.Join(f.root, ".launcher-resource-cache.json"))
	if err != nil {
		t.Fatal(err)
	}
	if string(ledgerAfter) != string(ledgerBefore) {
		t.Error("配对修复不许写受管资源账本")
	}
	// ⑤ 别的文件一个字节都没动（备份目录与被换掉的配置除外）。
	requireUntouched(t, before, snapTree(t, f.root), profileRel, backupDir+"/pvf-default-20261005-160000.json")
	// ⑥ 复核：修完之后又问了程序本人一次（同一次点击里守卫先问过一次）。
	if f.probes != 2 {
		t.Errorf("应当问程序本人 2 次（修复前判方向、修复后复核），实际 %d", f.probes)
	}
	// ⑦ 日志说了为什么、说了备份在哪；非模态进度出口被用过（不是整屏遮罩）。
	text := logText(log)
	for _, want := range []string{"本机配置与服务端程序不匹配：按发布源修复配对", "修复", backupDir} {
		if !strings.Contains(text, want) {
			t.Errorf("日志里缺少 %q：\n%s", want, text)
		}
	}
	if step == 0 {
		t.Error("进度回调一次都没被调用：这条路的进度必须走非模态出口（日志 + 按钮旁提示）")
	}
	// ⑧ 体检行要能看到"修过什么、备份在哪"。措辞刻意不是"自动修复"（是玩家点的「修复」）。
	note := LastRepairNote(f.root)
	if !strings.Contains(note, "pvf-default-20261005-160000.json") || !strings.Contains(note, "按发布源修复过") {
		t.Errorf("体检行的说明必须带上备份路径与「修过」这件事：\n%s", note)
	}
	if strings.Contains(note, "自动修复") {
		t.Errorf("体检行不许说成「自动修复」：这一对是玩家点了「修复」才换的（业主决策：不许静默自愈）：\n%s", note)
	}
}

// TestEnsureMatchingShortCircuitsWhenThePairAlreadyMatches：本来就匹配 ⇒ **零网络、零写入**。
func TestEnsureMatchingShortCircuitsWhenThePairAlreadyMatches(t *testing.T) {
	release := cleanRelease()
	f := newFixture(t, probeModel{}, release) // 程序接受这份配置
	before := snapTree(t, f.root)

	if err := EnsureMatching(context.Background(), Options{Root: f.root, Log: logbus.New(20)}); err != nil {
		t.Fatalf("一致时不该报错：%v", err)
	}
	if len(release.asked) != 0 {
		t.Fatalf("一致时不许取任何包（零网络），实际 %v", release.asked)
	}
	if f.probes != 1 {
		t.Errorf("一致时只该问程序本人一次，实际 %d", f.probes)
	}
	requireUntouched(t, before, snapTree(t, f.root))
	if note := LastRepairNote(f.root); note != "" {
		t.Errorf("没修过就不该有「修复说明」：%s", note)
	}
}

// TestEnsureMatchingFailsLoudlyWhenSourceUnreachable：源不可达 ⇒ 大声失败 + **一个字节都不动**。
func TestEnsureMatchingFailsLoudlyWhenSourceUnreachable(t *testing.T) {
	release := cleanRelease()
	release.err = errors.New("dial tcp: connect: network is unreachable")
	f := newFixture(t, probeModel{unknownKey: fieldKey}, release)
	writeLedger(t, f.root, strings.Repeat("ab", 32))
	before := snapTree(t, f.root)

	err := EnsureMatching(context.Background(), Options{Root: f.root, Log: logbus.New(40)})
	if err == nil {
		t.Fatal("取不到包时必须大声失败（修不好 = 玩家起不来，绝不能假装成功）")
	}
	msg := err.Error()
	// 方向准确的处置必须原样带出来（现场两次失败都是因为方向说错了）。
	for _, want := range []string{fieldKey, "没有任何文件被改动", "强制编译服务端"} {
		if !strings.Contains(msg, want) {
			t.Errorf("失败文案里缺少 %q：\n%s", want, msg)
		}
	}
	requireUntouched(t, before, snapTree(t, f.root))
	if _, statErr := os.Stat(filepath.Join(f.root, filepath.FromSlash(backupDir))); !os.IsNotExist(statErr) {
		t.Errorf("没有替换发生就不该留下备份目录：%v", statErr)
	}
}

// TestEnsureMatchingRefetchesOnlyTheMismatchedHalfProgram：错在**程序**那一半时只取回 server-bin。
//
// 判据来自盘上的服务端源码：它认识配置里的键、而盘上那份程序不认识 ⇒ 程序旧、源码新
// （守卫的 directionProgramStale）。配置那一半保持原样。
func TestEnsureMatchingRefetchesOnlyTheMismatchedHalfProgram(t *testing.T) {
	// 源码认识这个键；盘上那份程序文件带 STALE 标记（= 旧构建）。
	release := cleanRelease()
	f := newFixture(t, probeModel{staleMarker: "STALE"}, release)
	writeFile(t, f.root, sourceRel, "package launcher\n\n// "+fieldKey+"\n")
	writeLedger(t, f.root, sha256Of(t, f.root, profileRel)) // 账本与盘上一致 ⇒ 不算"配置被改过"

	before := snapTree(t, f.root)
	profileBefore, err := os.ReadFile(filepath.Join(f.root, filepath.FromSlash(profileRel)))
	if err != nil {
		t.Fatal(err)
	}
	if err := EnsureMatching(context.Background(), Options{Root: f.root, Log: logbus.New(80)}); err != nil {
		t.Fatalf("换回程序那一半之后这一对应当读得通：%v", err)
	}
	if len(release.asked) != 1 || strings.Join(release.asked[0], ",") != ServerBinPackage {
		t.Fatalf("应当只取回 %s（配置那一半没错），实际 %v", ServerBinPackage, release.asked)
	}
	// 配置一个字节没动；程序被换成发布版本。
	profileAfter, err := os.ReadFile(filepath.Join(f.root, filepath.FromSlash(profileRel)))
	if err != nil {
		t.Fatal(err)
	}
	if string(profileAfter) != string(profileBefore) {
		t.Error("配置那一半没错就不该被碰")
	}
	program := filepath.Join(f.root, filepath.FromSlash(programRel))
	body, err := os.ReadFile(program)
	if err != nil {
		t.Fatal(err)
	}
	if !strings.Contains(string(body), "FRESH") {
		t.Fatalf("程序应当被换成发布版本，实际 %q", string(body))
	}
	// 程序那一半的旧文件也有时间戳备份（同一个备份目录，文件名带时间戳）；
	// 允许变动的只有 server-bin 这个包里声明的文件（补下的 wireprobe-pvf.exe 也算它自己的）。
	requireUntouched(t, before, snapTree(t, f.root),
		programRel,
		"server/work/dfo-lan/bin/wireprobe-pvf.exe",
		backupDir+"/dfolauncher-20261005-160000.exe")
	if _, err := os.Stat(filepath.Join(f.root, filepath.FromSlash(backupDir), "dfolauncher-20261005-160000.exe")); err != nil {
		t.Errorf("被换掉的程序必须留一份时间戳备份：%v", err)
	}
}

// TestEnsureMatchingEscalatesThenFailsLoudlyWithBackupsKept：一轮不够（发布源那一份配置自己也带着
// 这些键）时，会把另一半也换成同一版（"一对必然匹配"）；两轮仍不通 ⇒ 大声失败，且已经换掉的文件
// 都有备份（绝不半写、绝不假装成功）。
func TestEnsureMatchingEscalatesThenFailsLoudlyWithBackupsKept(t *testing.T) {
	release := cleanRelease()
	// 发布源那份配置**也**带着这个键（发布方这一对本身就是错的）：换配置修不好。
	release.files[ConfigsPackage]["configs/pvf-default.json"] =
		`{"binary":"bin/wireprobe-pvf.exe","environment":{"` + fieldKey + `":"9"}}`
	f := newFixture(t, probeModel{unknownKey: fieldKey}, release)
	writeLedger(t, f.root, strings.Repeat("ab", 32))

	err := EnsureMatching(context.Background(), Options{Root: f.root, Log: logbus.New(80)})
	if err == nil {
		t.Fatal("两轮都还读不通时必须大声失败，绝不假装成功")
	}
	if len(release.asked) != 2 ||
		strings.Join(release.asked[0], ",") != ConfigsPackage ||
		strings.Join(release.asked[1], ",") != ServerBinPackage {
		t.Fatalf("应当先换配置、再换程序（一对必然匹配），实际 %v", release.asked)
	}
	msg := err.Error()
	if !strings.Contains(msg, "已经被替换掉的文件") || !strings.Contains(msg, backupDir) {
		t.Errorf("失败文案必须说清盘上被换掉了什么、备份在哪：\n%s", msg)
	}
	if !strings.Contains(msg, fieldKey) {
		t.Errorf("失败文案必须带上守卫那份方向准确的处置（点名那个键）：\n%s", msg)
	}
}

// TestEnsureMatchingGateStopsBeforeWritingAnything：闸门（会话在跑 / 正在编译）说不行时，
// 一个字节都不写、也不发任何请求。
func TestEnsureMatchingGateStopsBeforeWritingAnything(t *testing.T) {
	release := cleanRelease()
	f := newFixture(t, probeModel{unknownKey: fieldKey}, release)
	before := snapTree(t, f.root)

	err := EnsureMatching(context.Background(), Options{
		Root: f.root, Log: logbus.New(40),
		Gate: func() error { return errors.New("游戏环境正在运行，请先点「停止游戏」") },
	})
	if err == nil {
		t.Fatal("闸门说不行时必须把原因交回来（本次启动不能继续）")
	}
	if !strings.Contains(err.Error(), "本次没有改动任何文件") {
		t.Errorf("必须如实说盘上没动过任何文件：\n%s", err.Error())
	}
	if len(release.asked) != 0 {
		t.Fatalf("闸门拦下之后不许取包，实际 %v", release.asked)
	}
	requireUntouched(t, before, snapTree(t, f.root))
}

// TestEnsureMatchingIsSingleFlight：另一次修复正在跑时，第二次调用直接返回（绝不并发写同一批文件）。
func TestEnsureMatchingIsSingleFlight(t *testing.T) {
	release := cleanRelease()
	release.blocked = make(chan struct{})
	f := newFixture(t, probeModel{unknownKey: fieldKey}, release)
	writeLedger(t, f.root, strings.Repeat("ab", 32))

	done := make(chan error, 1)
	go func() { done <- EnsureMatching(context.Background(), Options{Root: f.root, Log: logbus.New(40)}) }()

	// 等第一轮真的进到"取包"这一步（单飞位已被占住）。
	deadline := time.Now().Add(5 * time.Second)
	for len(release.asked) == 0 && time.Now().Before(deadline) {
		time.Sleep(2 * time.Millisecond)
	}
	if len(release.asked) == 0 {
		t.Fatal("第一次修复没有走到取包这一步（用例前提不成立）")
	}
	second := EnsureMatching(context.Background(), Options{Root: f.root, Log: logbus.New(40)})
	if second == nil || !strings.Contains(second.Error(), "正在进行中") {
		t.Fatalf("第二次调用必须被单飞挡下，实际 %v", second)
	}
	close(release.blocked)
	if err := <-done; err != nil {
		t.Fatalf("第一次修复应当成功：%v", err)
	}
	if len(release.asked) != 1 {
		t.Fatalf("单飞期间只该取一轮包，实际 %v", release.asked)
	}
}

// TestPlanPicksTheHalfTheEvidencePointsAt：方向判据（纯函数）逐分支。
func TestPlanPicksTheHalfTheEvidencePointsAt(t *testing.T) {
	cases := []struct {
		name string
		m    *check.PairMismatch
		want string
	}{
		{"一致/无法判定 ⇒ 不修", nil, ""},
		{"账本说配置被发布通道之外改过 ⇒ 只换配置",
			&check.PairMismatch{LedgerKnown: true, LedgerSame: false, ProgramStale: true}, ConfigsPackage},
		{"源码认识这些键、程序不认识 ⇒ 只换程序",
			&check.PairMismatch{SourcePresent: true, ProgramStale: true}, ServerBinPackage},
		{"配置比程序与源码都新 ⇒ 先换程序",
			&check.PairMismatch{SourcePresent: true, ConfigAhead: true}, ServerBinPackage},
		{"方向不明（盘上没有源码）⇒ 两份一起换到同一版",
			&check.PairMismatch{}, ServerBinPackage + "," + ConfigsPackage},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			if got := strings.Join(plan(c.m), ","); got != c.want {
				t.Fatalf("plan = %q，want %q", got, c.want)
			}
		})
	}
}

func logText(log *logbus.Bus) string {
	var b strings.Builder
	for _, line := range log.Snapshot() {
		b.WriteString(line.Level)
		b.WriteString(" ")
		b.WriteString(line.Text)
		b.WriteString("\n")
	}
	return b.String()
}
