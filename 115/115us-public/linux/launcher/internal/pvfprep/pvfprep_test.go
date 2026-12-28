package pvfprep

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

// writeClient 造一个最小客户端三件套，返回 (root, clientDir)。
// 内层 PVF 现在只由服务端的 Go 生成器产出（dfolauncher prepare-inner-pvf），测试里不再需要任何 Python。
func writeClient(t *testing.T, exe, sk, script []byte) (string, string) {
	t.Helper()
	root := t.TempDir()
	client := filepath.Join(root, "client")
	if err := os.MkdirAll(client, 0o755); err != nil {
		t.Fatal(err)
	}
	for name, data := range map[string][]byte{"DFO.exe": exe, "sk.dat": sk, "Script.pvf": script} {
		if err := os.WriteFile(filepath.Join(client, name), data, 0o644); err != nil {
			t.Fatal(err)
		}
	}
	return root, client
}

func sha(b []byte) string {
	h := sha256.Sum256(b)
	return hex.EncodeToString(h[:])
}

// writeInner 把内层归档落到默认路径（decide 会 stat 它，所以"有 inner"的用例必须先写盘）。
func writeInner(t *testing.T, root string, inner []byte) string {
	t.Helper()
	p := InnerPVFPath(root)
	if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(p, inner, 0o644); err != nil {
		t.Fatal(err)
	}
	return p
}

// makeManifest 造一份"与给定客户端相符"的清单，并在 inner 存在时补上 inner 指纹。
func makeManifest(t *testing.T, root, client string, inner []byte) Manifest {
	t.Helper()
	in := ClientInputsFor(client)
	exe, _ := HashFile(in.Exe)
	sk, _ := HashFile(in.SkDat)
	scr, _ := HashFile(in.Script)
	states, err := captureStates(in)
	if err != nil {
		t.Fatal(err)
	}
	mf := Manifest{
		Format:    ManifestFormat,
		Decoder:   "pvf_archive.wrapper_keys/aes",
		ClientExe: Fingerprint{Path: in.Exe, Size: int64(len(mustRead(t, in.Exe))), SHA256: exe},
		SkDat:     Fingerprint{Path: in.SkDat, Size: int64(len(mustRead(t, in.SkDat))), SHA256: sk},
		Outer:     Fingerprint{Path: in.Script, Size: int64(len(mustRead(t, in.Script))), SHA256: scr},
		Inner:     Fingerprint{Path: InnerPVFPath(root), Size: int64(len(inner)), SHA256: sha(inner)},
		Cache:     states,
	}
	return mf
}

func mustRead(t *testing.T, p string) []byte {
	t.Helper()
	b, err := os.ReadFile(p)
	if err != nil {
		t.Fatal(err)
	}
	return b
}

// TestDecideStateTable 逐条覆盖四态表（decide 是纯函数，直接构造入参验判定）。
func TestDecideStateTable(t *testing.T) {
	root, client := writeClient(t, []byte("exe"), []byte("sk"), []byte("script"))
	in := ClientInputsFor(client)
	inner := []byte("inner-bytes")
	innerPath := writeInner(t, root, inner)

	// 造一个与当前客户端相符的清单。
	good := makeManifest(t, root, client, inner)
	_ = in

	cases := []struct {
		name          string
		innerExists   bool
		mf            Manifest
		mfErr         error
		wantRebuild   bool
		wantReasonSub string
	}{
		{"无 inner", false, Manifest{}, os.ErrNotExist, true, "不存在"},
		{"有 inner 但无清单", true, Manifest{}, os.ErrNotExist, true, "不可信"},
		{"有 inner + 清单相符", true, good, nil, false, "复用"},
		{"有 inner + 清单格式不符", true, replaceFormat(good, "other_format"), nil, true, "格式不符"},
	}

	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			rebuild, reason := decide(in, innerPath, tc.mf, tc.mfErr, tc.innerExists)
			if rebuild != tc.wantRebuild {
				t.Fatalf("rebuild = %v, want %v (reason=%q)", rebuild, tc.wantRebuild, reason)
			}
			if !contains(reason, tc.wantReasonSub) {
				t.Fatalf("reason %q 不含 %q", reason, tc.wantReasonSub)
			}
		})
	}
}

// TestDecideRebuildsWhenClientExeChanges 验证"三件套"的关键语义：
// 只改 DFO.exe（Script.pvf 一字未动）也必须判定重建 —— 因为解包密钥来自 DFO.exe。
func TestDecideRebuildsWhenClientExeChanges(t *testing.T) {
	root, client := writeClient(t, []byte("exe-v1"), []byte("sk"), []byte("script"))
	in := ClientInputsFor(client)
	inner := []byte("inner")
	innerPath := writeInner(t, root, inner)
	good := makeManifest(t, root, client, inner)

	// 先确认基线是"复用"。
	if rebuild, reason := decide(in, innerPath, good, nil, true); rebuild {
		t.Fatalf("基线应为复用，实际重建：%s", reason)
	}

	// 只换 DFO.exe，其他不动。
	time.Sleep(10 * time.Millisecond) // 保证 mtime_ns 变化
	if err := os.WriteFile(in.Exe, []byte("exe-v2-different"), 0o644); err != nil {
		t.Fatal(err)
	}
	rebuild, reason := decide(in, innerPath, good, nil, true)
	if !rebuild {
		t.Fatalf("DFO.exe 变化后必须重建，实际复用（reason=%q）", reason)
	}
	if !contains(reason, "已变化") {
		t.Fatalf("reason %q 未指出客户端变化", reason)
	}
}

// TestDecideRebuildsWhenSkDatChanges sk.dat 同理（它体积极小，单独覆盖一次）。
func TestDecideRebuildsWhenSkDatChanges(t *testing.T) {
	root, client := writeClient(t, []byte("exe"), []byte("sk-v1"), []byte("script"))
	in := ClientInputsFor(client)
	inner := []byte("inner")
	innerPath := writeInner(t, root, inner)
	good := makeManifest(t, root, client, inner)

	time.Sleep(10 * time.Millisecond)
	if err := os.WriteFile(in.SkDat, []byte("sk-v2"), 0o644); err != nil {
		t.Fatal(err)
	}
	if rebuild, _ := decide(in, innerPath, good, nil, true); !rebuild {
		t.Fatal("sk.dat 变化后必须重建")
	}
}

// TestDecideFastPathIgnoresContentButCatchesSize 验证快路径只比三元组，
// 但 inner 被截断（size 变）时仍要重建。
func TestDecideFastPathIgnoresPhaseButCatchesSize(t *testing.T) {
	root, client := writeClient(t, []byte("exe"), []byte("sk"), []byte("script"))
	inner := []byte("inner-original")
	innerPath := writeInner(t, root, inner)
	good := makeManifest(t, root, client, inner)

	// inner 大小不符 ⇒ 重建（即便三件套没变）。
	short := replaceInner(good, int64(3))
	rebuild, reason := decide(ClientInputsFor(client), innerPath, short, nil, true)
	if !rebuild {
		t.Fatalf("inner 大小不符应重建，实际复用（reason=%q）", reason)
	}
	if !contains(reason, "大小不符") {
		t.Fatalf("reason %q 未指出大小问题", reason)
	}
}

// TestEnsureRejectsIncompleteClient 三件套不齐是硬边界，必须报错而不是兜底。
func TestEnsureRejectsIncompleteClient(t *testing.T) {
	root, client := writeClient(t, []byte("exe"), []byte("sk"), []byte("script"))
	// 删掉一个输入。
	if err := os.Remove(filepath.Join(client, "sk.dat")); err != nil {
		t.Fatal(err)
	}
	_, err := EnsureInnerPVF(context.Background(), root, client, nil)
	if err == nil {
		t.Fatal("三件套不齐应返回错误")
	}
	if !contains(err.Error(), "sk.dat") {
		t.Fatalf("错误未指出缺失项：%v", err)
	}
}

// TestEnsureRejectsMissingPreparer 缺内层 PVF 生成器（dfolauncher prepare-inner-pvf）时报明确错误 —— 
// 2026-10-05 业主决策"没有 python、不留回退"之后，这里不再有任何 Python 兜底。
func TestEnsureRejectsMissingPreparer(t *testing.T) {
	root, client := writeClient(t, []byte("exe"), []byte("sk"), []byte("script"))
	// 客户端齐全、inner 缺失 ⇒ 会走到生成，但 python 不存在。
	_, err := EnsureInnerPVF(context.Background(), root, client, nil)
	if err == nil {
		t.Fatal("缺 python 应报错")
	}
	if !contains(err.Error(), "prepare-inner-pvf") {
		t.Fatalf("错误未指出缺的是 Go 生成器：%v", err)
	}
}

// TestRotateStale 验证轮换改名：旧件被移走且带时间戳，不残留原名。
func TestRotateStale(t *testing.T) {
	dir := t.TempDir()
	inner := filepath.Join(dir, "Script.inner.pvf")
	mf := filepath.Join(dir, "Script.inner.manifest.json")
	if err := os.WriteFile(inner, []byte("old-inner"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(mf, []byte("old-mf"), 0o644); err != nil {
		t.Fatal(err)
	}

	stale := rotateStale(inner, mf)
	if stale == "" {
		t.Fatal("应返回被轮换的路径")
	}
	if isFile(inner) || isFile(mf) {
		t.Fatal("原名下仍存在文件")
	}
	matches, _ := filepath.Glob(inner + ".stale-*")
	if len(matches) != 1 {
		t.Fatalf("应留下 1 个备份，实际 %d", len(matches))
	}
	if got := mustRead(t, matches[0]); string(got) != "old-inner" {
		t.Fatalf("备份内容不符：%q", got)
	}
}

// TestRotateStaleNoopWhenAbsent 没有旧件时不报错、返回空串。
func TestRotateStaleNoopWhenAbsent(t *testing.T) {
	dir := t.TempDir()
	if got := rotateStale(filepath.Join(dir, "nope.pvf")); got != "" {
		t.Fatalf("无旧件应返回空串，实际 %q", got)
	}
}

// TestManifestRoundTrip 清单读写往返（含 cache 字段）。
func TestManifestRoundTrip(t *testing.T) {
	dir := t.TempDir()
	path := filepath.Join(dir, "m.json")
	mf := Manifest{
		Format:    ManifestFormat,
		ClientExe: Fingerprint{Path: "a", Size: 1, SHA256: "aa"},
		Inner:     Fingerprint{Path: "b", Size: 2, SHA256: "bb"},
		Cache:     []InputState{{Name: "DFO.exe", Size: 1, MtimeNS: 42}},
	}
	if err := SaveManifest(path, mf); err != nil {
		t.Fatal(err)
	}
	got, err := LoadManifest(path)
	if err != nil {
		t.Fatal(err)
	}
	if got.Format != ManifestFormat || got.ClientExe.SHA256 != "aa" || len(got.Cache) != 1 || got.Cache[0].MtimeNS != 42 {
		t.Fatalf("往返结果不符：%+v", got)
	}
}

// TestLoadManifestRejectsBadJSON 坏 JSON 要返回错误（调用方据此判"不可信"→ 重建）。
func TestLoadManifestRejectsBadJSON(t *testing.T) {
	dir := t.TempDir()
	path := filepath.Join(dir, "bad.json")
	if err := os.WriteFile(path, []byte("{not json"), 0o644); err != nil {
		t.Fatal(err)
	}
	if _, err := LoadManifest(path); err == nil {
		t.Fatal("坏 JSON 应报错")
	}

	// 空 format 也算不可信。
	empty := filepath.Join(dir, "empty.json")
	data, _ := json.Marshal(map[string]any{"client_exe": map[string]any{}})
	os.WriteFile(empty, data, 0o644)
	if _, err := LoadManifest(empty); err == nil {
		t.Fatal("缺 format 应报错")
	}
}

// TestPaths 路径约定（inner/manifest 同目录，脚本在模块根下）。
func TestPaths(t *testing.T) {
	root := filepath.FromSlash("R:/pack")
	if got := InnerPVFPath(root); got != filepath.Join(root, "server", "work", "client-build", "Script.inner.pvf") {
		t.Fatalf("InnerPVFPath = %s", got)
	}
	if got := ManifestPath(root); filepath.Dir(got) != filepath.Dir(InnerPVFPath(root)) {
		t.Fatalf("manifest 应与 inner 同目录：%s", got)
	}

}

func TestClientInputsForMissing(t *testing.T) {
	root, client := writeClient(t, []byte("e"), []byte("s"), []byte("p"))
	_ = root
	if m := ClientInputsFor(client).Missing(); len(m) != 0 {
		t.Fatalf("三件套齐全却报缺失：%v", m)
	}
	os.Remove(filepath.Join(client, "DFO.exe"))
	if m := ClientInputsFor(client).Missing(); len(m) != 1 || m[0] != "DFO.exe" {
		t.Fatalf("缺失判定错误：%v", m)
	}
}

// ---- 测试小工具 ----

func contains(s, sub string) bool {
	return len(sub) == 0 || (len(s) >= len(sub) && indexOf(s, sub) >= 0)
}

func indexOf(s, sub string) int {
	for i := 0; i+len(sub) <= len(s); i++ {
		if s[i:i+len(sub)] == sub {
			return i
		}
	}
	return -1
}

func replaceFormat(m Manifest, f string) Manifest { m.Format = f; return m }
func replaceInner(m Manifest, size int64) Manifest { m.Inner.Size = size; return m }

// 内层 PVF 的生成器选择：只认服务端自带的 Go 生成器（2026-10-05 起没有 Python 回退）。
// 词元匹配必须严格：`prepare-inner-pvf-extra`、`--prepare-inner-pvf` 都不算"自述支持"。
func TestHelpSupportsSubcommand(t *testing.T) {
	cases := []struct {
		name string
		help string
		want bool
	}{
		{"usage 里出现", "dfolauncher — DFO 115us orchestration\nUsage:\n  dfolauncher prepare-inner-pvf [--root <path>]\n", true},
		{"带方括号参数", "dfolauncher prepare-inner-pvf [--client <dir>] [--force]", true},
		{"旧构建没有该子命令", "Usage:\n  dfolauncher stop [--root <path>]\n  dfolauncher check\n", false},
		{"只是更长词元的前缀", "dfolauncher prepare-inner-pvf-extra", false},
		{"只出现在参数里", "dfolauncher launch --prepare-inner-pvf", false},
		{"空 help", "", false},
	}
	for _, c := range cases {
		if got := HelpSupportsSubcommand(c.help, "prepare-inner-pvf"); got != c.want {
			t.Errorf("%s：得到 %v，期望 %v", c.name, got, c.want)
		}
	}
}

// 候选顺序：.exe 在前、无扩展名兜底（跨平台布局）。
func TestPreparerCandidatesOrder(t *testing.T) {
	root := t.TempDir()
	got := PreparerCandidates(root)
	if len(got) != 2 {
		t.Fatalf("应有 2 个候选，实际 %d：%v", len(got), got)
	}
	if filepath.Base(got[0]) != "dfolauncher.exe" || filepath.Base(got[1]) != "dfolauncher" {
		t.Fatalf("候选顺序不对：%v", got)
	}
	if filepath.Base(filepath.Dir(got[0])) != "bin" {
		t.Fatalf("候选应落在 server/work/dfo-lan/bin：%v", got[0])
	}
}

// 选择器：存在 + 自述支持才选中；旧构建（--help 无该子命令）必须落空 → 调用方直接报错（没有回退）。
func TestGoPreparerFor(t *testing.T) {
	root := t.TempDir()
	bin := filepath.Join(root, "server", "work", "dfo-lan", "bin")
	if err := os.MkdirAll(bin, 0o755); err != nil {
		t.Fatal(err)
	}
	exe := filepath.Join(bin, "dfolauncher.exe")
	if err := os.WriteFile(exe, []byte("stub"), 0o644); err != nil {
		t.Fatal(err)
	}

	orig := goPreparerHelp
	defer func() { goPreparerHelp = orig }()

	// ① 旧构建：不支持 → 不选中（调用方据此报"请更新服务端程序"）
	goPreparerHelp = func(string) string { return "Usage:\n  dfolauncher stop [--root <path>]\n" }
	if got, ok := goPreparerFor(root); ok {
		t.Fatalf("旧构建不该被选中，实际 %s", got)
	}

	// ② 新构建：支持 → 选中该 exe
	goPreparerHelp = func(p string) string {
		if p != exe {
			t.Errorf("探测了错误的可执行文件：%s", p)
		}
		return "Usage:\n  dfolauncher prepare-inner-pvf [--root <path>]\n"
	}
	got, ok := goPreparerFor(root)
	if !ok || got != exe {
		t.Fatalf("应选中 %s，实际 (%s, %v)", exe, got, ok)
	}

	// ③ 没有二进制 → 不选中
	if err := os.Remove(exe); err != nil {
		t.Fatal(err)
	}
	if _, ok := goPreparerFor(root); ok {
		t.Fatal("没有二进制时不该选中")
	}
}

// 生成器缺失或执行失败时**直接报错**（2026-10-05 业主决策"没有 python、不留回退"之后没有兜底路径）。
func TestRunPrepareFailsLoudlyWithoutPreparer(t *testing.T) {
	root := t.TempDir()
	bin := filepath.Join(root, "server", "work", "dfo-lan", "bin")
	if err := os.MkdirAll(bin, 0o755); err != nil {
		t.Fatal(err)
	}
	in := ClientInputsFor(filepath.Join(root, "client"))

	// ① 连二进制都没有：错误要点明候选路径与子命令，玩家据此去更新服务端程序
	_, err := runPrepare(context.Background(), root, in, InnerPVFPath(root), ManifestPath(root))
	if err == nil {
		t.Fatal("缺少生成器时应报错")
	}
	if !strings.Contains(err.Error(), "prepare-inner-pvf") || !strings.Contains(err.Error(), "dfolauncher") {
		t.Fatalf("错误未指出缺什么：%v", err)
	}

	// ② 有二进制但执行失败（桩文件不是真可执行）：同样直接失败，不许静默、不许退回 Python
	if err := os.WriteFile(filepath.Join(bin, "dfolauncher.exe"), []byte("not-a-pe"), 0o644); err != nil {
		t.Fatal(err)
	}
	orig := goPreparerHelp
	defer func() { goPreparerHelp = orig }()
	goPreparerHelp = func(string) string { return "  dfolauncher prepare-inner-pvf [--root <path>]" }
	if _, err := runPrepare(context.Background(), root, in, InnerPVFPath(root), ManifestPath(root)); err == nil {
		t.Fatal("生成器执行失败时应报错（不再回退）")
	}
}
