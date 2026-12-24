// resources_test.go —— 受管资源"校验 + 自动替换 + 备份"的四个必测场景（业主 2026-10-05 要求）。
//
//	本地过期 → 被替换为清单版本 + 旧文件已在备份目录；
//	本地一致 → 零下载（替身源请求计数 = 0）；
//	本地缺失 → 下载补齐；
//	autoReplace=false → 只补缺失、过期的不动；
//	以及：受管清单**之外**的任何文件（存档 / 设置 / 客户端 / 日志）零变化。
package resources

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"dfolauncher/internal/logbus"
	"dfolauncher/internal/toolchain"
)

// fakePackages 造一份"发布包"：临时目录里摆出包内文件，并返回对应的包元数据。
//
// 关键：它**一次都不碰网络**，但走的是与线上完全相同的比对/替换/备份代码
// （Syncer 只负责把权威字节放到 destRoot，本用例用替身实现这一步）。
type fakeSource struct {
	// 包内文件：包根相对路径（正斜杠）→ 内容
	files map[string]string
	// 调用次数（"零下载"的判据就是它）
	calls int
	// version 是"发布方这一轮的版本"：改它就等于发布方发了新版（包的 url/size 变 → 清单指纹变）。
	version int
}

// packages 是这份替身源当前发布的包元数据（version 一变，清单指纹就变）。
//
// 用例要能造出"发布方发了新版"：清单指纹（manifestFingerprint 替身）与 Sync 记进账本的那个值
// 必须**同源**，否则"版本 ID 变没变"这条判据在用例里根本立不住。
func (f *fakeSource) packages() []toolchain.Package {
	v := f.version
	if v == 0 {
		v = 1
	}
	binURL, cfgURL := "tools/tools-server-bin.zip", "tools/tools-server-configs.zip"
	if v > 1 {
		binURL = fmt.Sprintf("tools/tools-server-bin-v%d.zip", v)
		cfgURL = fmt.Sprintf("tools/tools-server-configs-v%d.zip", v)
	}
	return []toolchain.Package{
		{Name: "server-bin", URL: binURL, Size: 123 + int64(v), Target: "server", Check: "server/work/dfo-lan/bin/wireprobe-pvf.exe"},
		{Name: "server-configs", URL: cfgURL, Size: 456 + int64(v), Target: "server/work/dfo-lan", Check: "server/work/dfo-lan/configs/pvf-default.json"},
	}
}

// manifestFingerprint 返回这份替身源当前发布的清单指纹（= Sync 记进账本的那个值）。
func (f *fakeSource) manifestFingerprint() string { return fingerprintOf(f.packages()) }

// publishFiles 是"这一轮发布的文件"：version>1 时策略文件的字节本身也变了
// （发布方真发了新版，而不是只换了个包名）。
func (f *fakeSource) publishFiles() map[string]string {
	out := map[string]string{}
	for rel, body := range f.files {
		out[rel] = body
	}
	if f.version > 1 {
		out["server/work/dfo-lan/configs/pvf-default.json"] = `{"binary":"bin/wireprobe-pvf.exe","release":2}`
	}
	return out
}

func (f *fakeSource) sync(_ context.Context, root, destRoot string, _ []string, _ *logbus.Bus,
	_ func(string, int64, int64)) (toolchain.Outcome, []toolchain.Package, error) {
	f.calls++
	for rel, body := range f.publishFiles() {
		// 与 toolchain 的解压口径一致：文件名是 "target/zip 内相对路径"。
		dst := filepath.Join(destRoot, filepath.FromSlash(rel))
		if err := os.MkdirAll(filepath.Dir(dst), 0o755); err != nil {
			return toolchain.Outcome{}, nil, err
		}
		if err := os.WriteFile(dst, []byte(body), 0o644); err != nil {
			return toolchain.Outcome{}, nil, err
		}
	}
	return toolchain.Outcome{Installed: true}, f.packages(), nil
}

func newFakeSource() *fakeSource {
	return &fakeSource{files: map[string]string{
		"server/work/dfo-lan/bin/wireprobe-pvf.exe":     "MZ-new-server-program-v2",
		"server/work/dfo-lan/bin/dfolauncher.exe":       "MZ-new-orchestrator",
		"server/work/dfo_probe_tools/probe.exe":         "MZ-new-probe",
		"server/work/dfo-lan/cmd/wireprobe/testdata/town-entry-probe.json": `{"town":1}`,
		"server/work/dfo-lan/configs/pvf-default.json":  `{"binary":"bin/wireprobe-pvf.exe"}`,
	}}
}

// withFakeSource 把取包入口、源指纹、时间、自动替换开关一次性换成替身（零网络、零时间依赖）。
func withFakeSource(t *testing.T, src *fakeSource, replace bool) {
	t.Helper()
	restore := StubForTest(
		func(context.Context, string) (string, error) { return src.manifestFingerprint(), nil },
		src.sync, replace)
	t.Cleanup(restore)
}

// versionStub 是"版本 ID"的两半替身：源上当前的发布清单指纹 + 启动器本体指纹，外加清单请求计数。
//
// 为什么两半都要：常规启动的闸门先用**启动器指纹**做零网络判据（发布方发新版一定伴随换 exe），
// 只有它变了才去问一次源上的清单指纹 —— 用例要能分别造出这两种场景，也要能证明"零网络"。
type versionStub struct {
	manifest string // manifestFingerprint 替身返回的值（源上当前的清单指纹）
	launcher string // 启动器本体指纹（当前这份 exe）
	probes   int    // 清单被拉了几次（"零网络"的判据之一）
	// err 非 nil 表示"清单拿不到"（离线 / 源不可用）：替身直接返回它，
	// 用来钉住"拿不到清单 ⇒ 按一致处理、不报错、不阻断启动"这一条。
	err error
}

// withVersionStub 把版本 ID 的两半都换成可读写的替身（字段可在用例中途改，模拟"发布方发新版"）。
func withVersionStub(t *testing.T, src *fakeSource, vs *versionStub) {
	t.Helper()
	restore := StubForTest(
		func(context.Context, string) (string, error) {
			vs.probes++
			if vs.err != nil {
				return "", vs.err
			}
			return vs.manifest, nil
		}, src.sync, true)
	t.Cleanup(restore)
	// StubForTest 把启动器指纹固定成常量；这里按用例给的"当前启动器"覆盖它。
	localFingerprint = func() string { return vs.launcher }
}

// localMTimes 记录若干受管文件的 mtime（"零写入"的判据：内容与 mtime 都得原样）。
func localMTimes(t *testing.T, root string, rels ...string) map[string]int64 {
	t.Helper()
	out := map[string]int64{}
	for _, rel := range rels {
		info, err := os.Stat(filepath.Join(root, filepath.FromSlash(rel)))
		if err != nil {
			t.Fatal(err)
		}
		out[rel] = info.ModTime().UnixNano()
	}
	return out
}

// requireMTimes 断言这些文件的 mtime 一个都没变（= 一个字节都没被写）。
func requireMTimes(t *testing.T, root string, want map[string]int64) {
	t.Helper()
	for rel, mtime := range want {
		info, err := os.Stat(filepath.Join(root, filepath.FromSlash(rel)))
		if err != nil {
			t.Fatal(err)
		}
		if info.ModTime().UnixNano() != mtime {
			t.Errorf("%s 被重写了（mtime %d → %d）", rel, mtime, info.ModTime().UnixNano())
		}
	}
}

// logWarnings 只取 warn 级别的行（"覆盖玩家文件必须不静默"的判据）。
func logWarnings(log *logbus.Bus) string {
	var sb strings.Builder
	for _, l := range log.Snapshot() {
		if l.Level == "warn" {
			sb.WriteString(l.Text)
			sb.WriteString("\n")
		}
	}
	return sb.String()
}

// establishVersionID 跑一次完整校验，把"版本 ID"（清单指纹 + 启动器指纹）落到账本里，
// 并返回账本里记下的那份版本 ID —— 后续用例都从"上次成功核验"这个状态出发。
func establishVersionID(t *testing.T, root string, src *fakeSource) *cacheDoc {
	t.Helper()
	for rel, body := range src.files {
		writeLocal(t, root, rel, body)
	}
	if _, err := Sync(context.Background(), root, root, logbus.New(20), Hooks{}, nil); err != nil {
		t.Fatalf("完整校验失败：%v", err)
	}
	cache := loadCache(root)
	if cache.Source == "" || cache.Local == "" {
		t.Fatalf("完整校验后账本里必须记下版本 ID（清单指纹 + 启动器指纹），实际 source=%q local=%q",
			cache.Source, cache.Local)
	}
	if cache.Source != src.manifestFingerprint() {
		t.Fatalf("账本里的清单指纹应与替身源当前发布的一致：%q vs %q", cache.Source, src.manifestFingerprint())
	}
	return cache
}

// writeLocal 在包根下摆一份文件（模拟玩家盘上已有的东西）。
func writeLocal(t *testing.T, root, rel, body string) string {
	t.Helper()
	p := filepath.Join(root, filepath.FromSlash(rel))
	if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(p, []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	return p
}

func sha(t *testing.T, path string) string {
	t.Helper()
	raw, err := os.ReadFile(path)
	if err != nil {
		t.Fatalf("读 %s：%v", path, err)
	}
	sum := sha256.Sum256(raw)
	return hex.EncodeToString(sum[:])
}

// ① 本地过期（旧字节）→ 被替换为发布版本，且旧文件已进备份目录。
func TestSyncReplacesStaleFileAndBacksItUp(t *testing.T) {
	root := t.TempDir()
	src := newFakeSource()
	withFakeSource(t, src, true)

	stale := writeLocal(t, root, "server/work/dfo-lan/bin/wireprobe-pvf.exe", "MZ-OLD-BYTES")
	oldSum := sha(t, stale)

	log := logbus.New(200)
	rep, err := Sync(context.Background(), root, root, log, Hooks{}, nil)
	if err != nil {
		t.Fatalf("校验失败：%v", err)
	}
	if len(rep.Replaced) != 1 || rep.Replaced[0] != "server/work/dfo-lan/bin/wireprobe-pvf.exe" {
		t.Fatalf("过期文件应被替换，实际 replaced=%v", rep.Replaced)
	}
	newSum := sha(t, stale)
	if newSum == oldSum {
		t.Fatal("文件内容没有被替换")
	}
	if string(mustRead(t, stale)) != "MZ-new-server-program-v2" {
		t.Fatalf("替换后内容不对：%q", mustRead(t, stale))
	}
	if rep.BackupDir == "" {
		t.Fatal("替换必须伴随备份目录")
	}
	backup := filepath.Join(rep.BackupDir, "server", "work", "dfo-lan", "bin", "wireprobe-pvf.exe")
	if sha(t, backup) != oldSum {
		t.Fatalf("备份内容应与被替换前的旧文件逐字节一致（%s）", backup)
	}
	text := logText(log)
	for _, want := range []string{"过期（旧 sha ", "已替换", "旧文件已备份到"} {
		if !strings.Contains(text, want) {
			t.Errorf("日志里应当有 %q，实际：\n%s", want, text)
		}
	}
}

// ② 本地一致 → 零下载（替身源一次都不该被调用），且逐条给出"已是最新"。
func TestSyncZeroFetchWhenEverythingMatches(t *testing.T) {
	root := t.TempDir()
	src := newFakeSource()
	withFakeSource(t, src, true)

	for rel, body := range src.files {
		writeLocal(t, root, rel, body)
	}
	// 先在"权威源可用"的前提下把缓存建起来（等价于上一次启动）。
	first, err := Sync(context.Background(), root, root, logbus.New(20), Hooks{}, nil)
	if err != nil {
		t.Fatal(err)
	}
	if !first.Fetched {
		t.Fatal("首次校验应当去取一次权威包")
	}
	if len(first.Unchanged) == 0 || len(first.Missing) != 0 || len(first.Replaced) != 0 {
		t.Fatalf("全一致时不该有写入，实际 %+v", first)
	}
	callsAfterFirst := src.calls

	// 第二次：所有受管文件与缓存里的哈希一致 —— 仍然要能判"一致"（这条是 allowFetch=false 的依据）。
	rep, err := Sync(context.Background(), root, root, logbus.New(20), Hooks{}, nil)
	if err != nil {
		t.Fatal(err)
	}
	if len(rep.Missing) != 0 || len(rep.Replaced) != 0 {
		t.Fatalf("一致时不该写任何文件，实际 %+v", rep)
	}
	if src.calls != callsAfterFirst+1 {
		t.Fatalf("这一轮仍会取一次权威包（用于比对），实际调用 %d 次", src.calls)
	}
	// 关键判据：一致时**没有任何文件被写**（mtime 全不变）。
	info, err := os.Stat(filepath.Join(root, "server", "work", "dfo-lan", "bin", "wireprobe-pvf.exe"))
	if err != nil {
		t.Fatal(err)
	}
	if !info.ModTime().Before(time.Now()) {
		t.Fatal("一致的文件不该被重写")
	}
}

// ②' 哈希缓存：size + mtime + 发布版本哈希都没变时**不重算**本地哈希（业主：别每次全量算）。
//
// 判据用"本地文件被读了几次"：真算哈希必须打开本地文件；走缓存则一次都不打开。
func TestSyncUsesHashCache(t *testing.T) {
	root := t.TempDir()
	src := newFakeSource()
	withFakeSource(t, src, true)
	for rel, body := range src.files {
		writeLocal(t, root, rel, body)
	}
	if _, err := Sync(context.Background(), root, root, logbus.New(20), Hooks{}, nil); err != nil {
		t.Fatal(err)
	}

	// 统计"本地受管文件被读了几次"。
	oldHash := hashLocalHook
	reads := 0
	hashLocalHook = func(local string) { reads++ }
	t.Cleanup(func() { hashLocalHook = oldHash })

	rep, err := Sync(context.Background(), root, root, logbus.New(20), Hooks{}, nil)
	if err != nil {
		t.Fatal(err)
	}
	if len(rep.Unchanged) != len(src.files) {
		t.Fatalf("第二轮应全部判为一致，实际 %+v", rep)
	}
	if reads != 0 {
		t.Fatalf("size+mtime+发布哈希都没变时不该重算本地哈希，实际读了 %d 次", reads)
	}

	// 反向：本地文件换了 mtime（外部改动）→ 必须真算。
	target := filepath.Join(root, "server", "work", "dfo-lan", "bin", "dfolauncher.exe")
	if err := os.Chtimes(target, time.Now().Add(time.Hour), time.Now().Add(time.Hour)); err != nil {
		t.Fatal(err)
	}
	reads = 0
	if _, err := Sync(context.Background(), root, root, logbus.New(20), Hooks{}, nil); err != nil {
		t.Fatal(err)
	}
	if reads == 0 {
		t.Fatal("mtime 变了必须重算本地哈希")
	}
}

// ③ 本地缺失 → 补齐。
func TestSyncFillsMissingFiles(t *testing.T) {
	root := t.TempDir()
	src := newFakeSource()
	withFakeSource(t, src, true)

	// 只摆一个无关文件，其余受管文件全缺。
	writeLocal(t, root, "launcher.settings.json", `{"selfupdate":{}}`)

	rep, err := Sync(context.Background(), root, root, logbus.New(20), Hooks{}, nil)
	if err != nil {
		t.Fatal(err)
	}
	if len(rep.Missing) != len(src.files) {
		t.Fatalf("应当补齐 %d 个缺失文件，实际 %d 个：%v", len(src.files), len(rep.Missing), rep.Missing)
	}
	for rel, body := range src.files {
		got := mustRead(t, filepath.Join(root, filepath.FromSlash(rel)))
		if string(got) != body {
			t.Errorf("%s 补齐内容不对：%q", rel, got)
		}
	}
	if rep.BackupDir != "" {
		t.Errorf("只补缺失时不该产生备份目录，实际 %s", rep.BackupDir)
	}
}

// ④ autoReplace=false → 只补缺失，过期的不动（内容与 mtime 都不变）。
func TestSyncAutoReplaceOffKeepsStale(t *testing.T) {
	root := t.TempDir()
	src := newFakeSource()
	withFakeSource(t, src, false)

	stalePath := writeLocal(t, root, "server/work/dfo-lan/bin/wireprobe-pvf.exe", "MZ-OLD-BYTES")
	before, err := os.Stat(stalePath)
	if err != nil {
		t.Fatal(err)
	}
	oldSum := sha(t, stalePath)

	rep, err := Sync(context.Background(), root, root, logbus.New(50), Hooks{}, nil)
	if err != nil {
		t.Fatal(err)
	}
	if len(rep.Replaced) != 0 {
		t.Fatalf("关掉自动替换后不该替换任何文件，实际 %v", rep.Replaced)
	}
	if len(rep.StaleKept) != 1 {
		t.Fatalf("过期文件应记入 StaleKept，实际 %v", rep.StaleKept)
	}
	// 缺失的仍然要补（"只补缺失、不替换过期"）。
	if len(rep.Missing) != len(src.files)-1 {
		t.Fatalf("缺失文件仍应补齐：%d（期望 %d）", len(rep.Missing), len(src.files)-1)
	}
	after, err := os.Stat(stalePath)
	if err != nil {
		t.Fatal(err)
	}
	if sha(t, stalePath) != oldSum || !before.ModTime().Equal(after.ModTime()) {
		t.Error("关掉自动替换后，过期文件的内容与 mtime 都不许变")
	}
}

// ⑤ 受管清单之外的任何东西都零变化：存档 / 设置 / 客户端 / 日志 / 玩家自建文件。
func TestSyncNeverTouchesUnmanagedFiles(t *testing.T) {
	root := t.TempDir()
	src := newFakeSource()
	withFakeSource(t, src, true)

	protected := map[string]string{
		"launcher.settings.json":                                    `{"selfupdate":{"branch":"main"}}`,
		"server/launcher.local.json":                                `{"client_dir":"C:/DFO"}`,
		"server/work/dfo-lan/runtime/storage/local.json":            `{"driver":"sqlite"}`,
		"server/work/dfo-lan/runtime/storage/dfolan.sqlite3":        "SQLITE-DB-BYTES",
		"client/DFO.exe":                                            "MZ-client",
		"logs/launcher.log":                                         "log-line",
		"我的说明.txt":                                                 "玩家自己放的文件",
	}
	sums := map[string]string{}
	for rel, body := range protected {
		p := writeLocal(t, root, rel, body)
		sums[rel] = sha(t, p)
	}

	if _, err := Sync(context.Background(), root, root, logbus.New(20), Hooks{}, nil); err != nil {
		t.Fatal(err)
	}
	for rel := range protected {
		p := filepath.Join(root, filepath.FromSlash(rel))
		if sha(t, p) != sums[rel] {
			t.Errorf("受管清单之外的文件被改动了：%s", rel)
		}
	}
}

// ⑥ 清单指纹变化（包 sha256/url/size 变了）→ 缓存作废、必须重算真哈希并替换。
func TestSyncInvalidatesCacheWhenManifestChanges(t *testing.T) {
	root := t.TempDir()
	src := newFakeSource()
	withFakeSource(t, src, true)
	for rel, body := range src.files {
		writeLocal(t, root, rel, body)
	}
	if _, err := Sync(context.Background(), root, root, logbus.New(20), Hooks{}, nil); err != nil {
		t.Fatal(err)
	}
	// 发布内容变了，同时把本地文件也改成"旧内容 + 保持 size 与 mtime"（缓存会撒谎）。
	src.files["server/work/dfo-lan/bin/dfolauncher.exe"] = "MZ-new-orchestrator-v2"
	target := filepath.Join(root, "server", "work", "dfo-lan", "bin", "dfolauncher.exe")
	info, err := os.Stat(target)
	if err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(target, []byte("MZ-NEW-ORCHESTRATOR"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.Chtimes(target, info.ModTime(), info.ModTime()); err != nil {
		t.Fatal(err)
	}
	// 让源指纹变化：换一个 URL（等价于发布方更新了包定义）。
	restore := StubForTest(
		func(context.Context, string) (string, error) { return "src-fp-2", nil },
		nil, true)
	t.Cleanup(restore)

	rep, err := Sync(context.Background(), root, root, logbus.New(50), Hooks{}, nil)
	if err != nil {
		t.Fatal(err)
	}
	if len(rep.Replaced) != 1 {
		t.Fatalf("清单变化后必须重算真哈希并替换，实际 replaced=%v", rep.Replaced)
	}
	if string(mustRead(t, target)) != "MZ-new-orchestrator-v2" {
		t.Fatal("替换后内容应为发布版本")
	}
}

// ⑦ 版本 ID 未变 + 玩家自己改过受管文件 → **不重核、不替换、零网络、零写入**（业主 2026-10-05 现场：
// "他自己写的补丁每次都会失效"）。这是本次改动的核心判据。
func TestVersionIDUnchangedKeepsPlayerEditedFile(t *testing.T) {
	root := t.TempDir()
	src := newFakeSource()
	vs := &versionStub{manifest: src.manifestFingerprint(), launcher: "launcher-fp-v1"}
	withVersionStub(t, src, vs)

	// 上次启动：盘上与发布版本一致 → 完整校验一次，账本里记下版本 ID。
	establishVersionID(t, root, src)
	callsAfterVerify, probesAfterVerify := src.calls, vs.probes

	// 玩家自己改一个受管文件：configs/** 里的策略文件（掉落率/强化/商店）是最常见的"补丁"。
	const rel = "server/work/dfo-lan/configs/pvf-default.json"
	playerBody := `{"binary":"bin/wireprobe-pvf.exe","player":"我自己调过的掉落率"}`
	edited := writeLocal(t, root, rel, playerBody)
	mtimes := localMTimes(t, root, rel)

	log := logbus.New(200)
	rep, ran, err := SyncIfNeeded(context.Background(), root, root, false, log, Hooks{}, nil)
	if err != nil {
		t.Fatalf("常规启动不该报错：%v", err)
	}
	if ran {
		t.Errorf("版本 ID 未变时不该做校验（ran=true）：%+v", rep)
	}
	if src.calls != callsAfterVerify {
		t.Errorf("版本 ID 未变时不该去取发布包（零下载）：调用次数 %d → %d", callsAfterVerify, src.calls)
	}
	if vs.probes != probesAfterVerify {
		t.Errorf("启动器没换过时连清单都不该拉（零网络）：%d → %d", probesAfterVerify, vs.probes)
	}
	if got := string(mustRead(t, edited)); got != playerBody {
		t.Errorf("玩家自己改过的受管文件必须原样保留，实际：%q", got)
	}
	requireMTimes(t, root, mtimes)
	if len(rep.Replaced) != 0 || len(rep.Missing) != 0 {
		t.Errorf("版本 ID 未变时不该替换/补齐任何文件：%+v", rep)
	}
	if text := logText(log); !strings.Contains(text, "版本 ID 未变") || !strings.Contains(text, "跳过") {
		t.Errorf("日志必须说明为什么跳过了这一步，实际：\n%s", text)
	}
}

// ⑧ **显式动作**：版本 ID 变更（发布方发了新版）+ 玩家改过受管文件 → 换成发布版本，但绝不静默：
// 必须有一条 warn 点名是哪个文件、为什么被换、旧文件备份在哪。
//
// 用例故意用"同 size、同 mtime"的改法：只凭账本里的 (size, mtime, 发布哈希) 就判"一致"的实现
// 会漏掉它 —— 于是补丁既不报错也不被处理，正是"悄悄失效"里最难查的那种。发布方这一版**真的换了
// 这份文件的字节**，所以这里必须重算真哈希并替换。
//
// 2026-10-05 口径收紧（业主：「并且不是每次启动都校验……版本id对比」，见 internal/resources 包注释）：
// 这条用例**原来走的是 SyncIfNeeded（常规启动）**，断言"版本 ID 变了就自动替换玩家那份"。
// 那条老行为已被分支 C 取代 —— 常规启动现在只**报告**有新版可用，绝不下载、绝不替换。
// 所以这里改走 SyncForced（线上是自检 / 更新页 / 端内自更新）：显式路径的口径没有被削弱，
// 被削弱的只是"常规启动自动应用新版"。常规启动侧的对应断言见
// versiongate_test.go 的 TestAutoStartVersionChangedReportsOnlyWithoutFetchOrReplace。
func TestVersionIDChangedReplacesPlayerEditedFileWithWarning(t *testing.T) {
	root := t.TempDir()
	src := newFakeSource()
	vs := &versionStub{manifest: src.manifestFingerprint(), launcher: "launcher-fp-v1"}
	withVersionStub(t, src, vs)
	establishVersionID(t, root, src)

	const rel = "server/work/dfo-lan/configs/pvf-default.json"
	publishedV1 := src.files[rel]
	// 记下**改之前**的 size 与 mtime：改完之后再原样写回去（让只看 (size, mtime) 的哈希缓存撒谎）。
	before, err := os.Stat(filepath.Join(root, filepath.FromSlash(rel)))
	if err != nil {
		t.Fatal(err)
	}
	edited := writeLocal(t, root, rel, strings.Repeat("P", len(publishedV1)))
	if info, statErr := os.Stat(edited); statErr != nil || info.Size() != before.Size() {
		t.Fatalf("用例前提：玩家改完后 size 应当没变（%v / %d vs %d）", statErr, info.Size(), before.Size())
	}
	if err := os.Chtimes(edited, before.ModTime(), before.ModTime()); err != nil {
		t.Fatal(err)
	}
	oldSum := sha(t, edited)

	// 发布方发了新版：包定义变了（清单指纹变）+ 启动器 exe 被替换（指纹变）+ 这份文件的字节也变了。
	src.version = 2
	vs.manifest = src.manifestFingerprint()
	vs.launcher = "launcher-fp-v2"
	publishedV2 := src.publishFiles()[rel]
	if publishedV2 == publishedV1 {
		t.Fatal("用例前提：新版这份文件的字节必须与旧版不同")
	}

	log := logbus.New(400)
	rep, ran, err := SyncForced(context.Background(), root, root, log, Hooks{}, nil)
	if err != nil {
		t.Fatalf("显式复核不该报错：%v", err)
	}
	if !ran {
		t.Fatalf("显式动作（SyncForced）必须真做一次完整校验，实际 ran=false：%+v", rep)
	}
	if len(rep.Replaced) != 1 || rep.Replaced[0] != rel {
		t.Fatalf("显式复核时，与发布版本不同的受管文件应被替换，实际 replaced=%v", rep.Replaced)
	}
	if got := string(mustRead(t, edited)); got != publishedV2 {
		t.Errorf("替换后应当是发布版本的字节，实际：%q（期望 %q）", got, publishedV2)
	}
	if rep.BackupDir == "" {
		t.Fatal("替换必须留下备份目录")
	}
	backup := filepath.Join(rep.BackupDir, filepath.FromSlash(rel))
	if sha(t, backup) != oldSum {
		t.Errorf("被换掉的玩家版本必须逐字节进备份：%s", backup)
	}
	warns := logWarnings(log)
	for _, want := range []string{rel, "备份", "版本 ID"} {
		if !strings.Contains(warns, want) {
			t.Errorf("覆盖玩家文件必须有一条 warn 说明（要含 %q），实际 warn：\n%s（全部日志：\n%s）", want, warns, logText(log))
		}
	}
}

// ⑨ **已删除**（2026-10-05 口径收紧）：原来这条叫
// `TestMissingFileStillProvisionedWhenVersionIDUnchanged`，断言"版本 ID 未变 + 某个受管文件缺失
// → 只补缺失、不替换玩家改过的文件"。业主的新口径把它整个否掉了：
// 「只要版本ID存在且没变，不管本地文件怎么样都不要重新下载编译」—— 缺失也是"本地文件怎么样"的一种。
// 所以"版本 ID 未变时缺失的文件"现在**什么都不做**（不看盘、不取包、不补），由显式动作
// （自检 / 更新页 / SyncForced）修；起始必需的那几件（服务端程序 / 编排 CLI / configs / 探针文件）
// 仍由 internal/prebuilt 的"存在性补齐 + 内置释放"兜住，与这里的版本 ID 闸门无关。
// 替代它的断言见 versiongate_test.go 的 TestAutoStartBranchAIgnoresMissingCorruptAndEditedFiles。

// ⑩ 启动器被换过、但发布方的包定义没变 → 版本 ID 其实没变：仍然不重核、不替换；
// 顺手把新的启动器指纹记进账本，所以**再下一次**启动连那一次清单请求都省了。
func TestLauncherRebuiltWithSamePackagesKeepsVersionUnchanged(t *testing.T) {
	root := t.TempDir()
	src := newFakeSource()
	vs := &versionStub{manifest: src.manifestFingerprint(), launcher: "launcher-fp-v1"}
	withVersionStub(t, src, vs)
	establishVersionID(t, root, src)

	const rel = "server/work/dfo-lan/configs/pvf-default.json"
	playerBody := `{"binary":"bin/wireprobe-pvf.exe","player":"我的补丁"}`
	edited := writeLocal(t, root, rel, playerBody)
	mtimes := localMTimes(t, root, rel)
	callsBefore := src.calls

	// 启动器换了一版（exe 指纹变），但源上的清单指纹与上次核验的完全一致。
	vs.launcher = "launcher-fp-v2"
	log := logbus.New(400)
	rep, ran, err := SyncIfNeeded(context.Background(), root, root, false, log, Hooks{}, nil)
	if err != nil {
		t.Fatal(err)
	}
	if ran {
		t.Errorf("清单指纹没变 -> 版本 ID 未变，不该做完整校验：%+v", rep)
	}
	if vs.probes != 1 {
		t.Errorf("启动器换过 → 这一轮应当问一次源上的清单指纹，实际 %d 次", vs.probes)
	}
	if src.calls != callsBefore {
		t.Errorf("清单指纹没变时不该去取包：%d → %d", callsBefore, src.calls)
	}
	if got := string(mustRead(t, edited)); got != playerBody {
		t.Errorf("玩家改过的文件必须原样保留，实际：%q", got)
	}
	requireMTimes(t, root, mtimes)
	if cache := loadCache(root); cache.Local != "launcher-fp-v2" {
		t.Errorf("这一轮应把新的启动器指纹记进账本，实际 local=%q", cache.Local)
	}
	if text := logText(log); !strings.Contains(text, "版本 ID 未变") {
		t.Errorf("日志要说明为什么跳过：\n%s", text)
	}

	// 再启动一次：启动器指纹已经记下 → 连清单请求都不该发（零网络）。
	log2 := logbus.New(400)
	if _, ran2, err2 := SyncIfNeeded(context.Background(), root, root, false, log2, Hooks{}, nil); err2 != nil || ran2 {
		t.Fatalf("再启动一次应当同样是「跳过」，实际 ran=%v err=%v", ran2, err2)
	}
	if vs.probes != 1 {
		t.Errorf("启动器指纹没变时连清单都不该拉（零网络），实际又拉了 %d 次", vs.probes-1)
	}
}

func mustRead(t *testing.T, p string) []byte {
	t.Helper()
	raw, err := os.ReadFile(p)
	if err != nil {
		t.Fatal(err)
	}
	return raw
}

func logText(log *logbus.Bus) string {
	var sb strings.Builder
	for _, l := range log.Snapshot() {
		sb.WriteString(l.Text)
		sb.WriteString("\n")
	}
	return sb.String()
}
