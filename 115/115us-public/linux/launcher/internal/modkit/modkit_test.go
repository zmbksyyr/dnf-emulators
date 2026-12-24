package modkit

import (
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func mustSHA(t *testing.T, b []byte) string {
	t.Helper()
	h := sha256.Sum256(b)
	return hex.EncodeToString(h[:])
}

func mustWrite(t *testing.T, path string, b []byte) {
	t.Helper()
	if err := os.MkdirAll(filepath.Dir(path), 0755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, b, 0644); err != nil {
		t.Fatal(err)
	}
}

func writeManifest(t *testing.T, dir string, m *Manifest) {
	t.Helper()
	b, err := json.Marshal(m)
	if err != nil {
		t.Fatal(err)
	}
	mustWrite(t, filepath.Join(dir, "mod.json"), b)
}

// newFixture 造一个最小客户端与独立资源包。
func newFixture(t *testing.T) (client, pack string) {
	t.Helper()
	client = t.TempDir()
	pack = t.TempDir()
	mustWrite(t, filepath.Join(client, "Fonts", "Old.ttf"), []byte("ORIGINAL-FONT-DATA"))
	mustWrite(t, filepath.Join(pack, "res", "New.ttf"), []byte("NEW-FONT-DATA"))
	mustWrite(t, filepath.Join(pack, "res", "Extra.NPK"), []byte("ADDED-NPK-DATA"))
	return client, pack
}

func fileContent(t *testing.T, path string) string {
	t.Helper()
	b, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	return string(b)
}

func manifestSHAOfFile(t *testing.T, dir string) string {
	t.Helper()
	h, _, err := FileSHA256(filepath.Join(dir, "mod.json"))
	if err != nil {
		t.Fatal(err)
	}
	return h
}

func baseManifest(pack string) *Manifest {
	return &Manifest{
		Schema: Schema, ID: "test.mod", Version: "1.0.0", Name: "测试 mod",
		Permissions: []string{PermFileWrite},
		Source:      SourceRef{Root: pack},
	}
}

func TestInstallUninstallReinstallRoundTrip(t *testing.T) {
	client, pack := newFixture(t)
	m := baseManifest(pack)
	m.Mounts = []Mount{
		{Kind: KindFileRepl, Target: "Fonts/Old.ttf", Source: "res/New.ttf",
			Size: int64(len("NEW-FONT-DATA")), SHA256: mustSHA(t, []byte("NEW-FONT-DATA"))},
		{Kind: KindFileAdd, Target: "Fonts/Extra.NPK", Source: "res/Extra.NPK",
			Size: int64(len("ADDED-NPK-DATA")), SHA256: mustSHA(t, []byte("ADDED-NPK-DATA"))},
	}
	dir := t.TempDir()
	writeManifest(t, dir, m)
	m = manifestForAPI(t, dir)

	// 第一次安装
	if _, err := Install(client, m, &Options{}); err != nil {
		t.Fatalf("install：%v", err)
	}
	if got := fileContent(t, filepath.Join(client, "Fonts", "Old.ttf")); got != "NEW-FONT-DATA" {
		t.Fatalf("替换未生效：%q", got)
	}
	if got := fileContent(t, filepath.Join(client, "Fonts", "Extra.NPK")); got != "ADDED-NPK-DATA" {
		t.Fatalf("新增未生效：%q", got)
	}

	// 重复安装：幂等（全部 already）
	res, err := Install(client, m, &Options{})
	if err != nil {
		t.Fatalf("reinstall：%v", err)
	}
	if res.Applied != 0 || res.Already != 2 {
		t.Fatalf("重装应全部 already，got applied=%d already=%d", res.Applied, res.Already)
	}

	// 卸载：逐字节还原 + 新增删除
	if _, err := Uninstall(client, m.ID, &Options{}); err != nil {
		t.Fatalf("uninstall：%v", err)
	}
	if got := fileContent(t, filepath.Join(client, "Fonts", "Old.ttf")); got != "ORIGINAL-FONT-DATA" {
		t.Fatalf("还原不是原版：%q", got)
	}
	if _, err := os.Stat(filepath.Join(client, "Fonts", "Extra.NPK")); !os.IsNotExist(err) {
		t.Fatalf("新增文件未被删除")
	}

	// 卸载后可重装
	if _, err := Install(client, m, &Options{}); err != nil {
		t.Fatalf("reinstall after uninstall：%v", err)
	}
}

// manifestForAPI 把磁盘上的 mod.json 重新载入（安装引擎用清单哈希做防篡改）。
func manifestForAPI(t *testing.T, dir string) *Manifest {
	t.Helper()
	m, err := LoadManifest(dir)
	if err != nil {
		t.Fatal(err)
	}
	return m
}

func TestConflictRejectedAtomically(t *testing.T) {
	client, pack := newFixture(t)
	mustWrite(t, filepath.Join(client, "Fonts", "Extra.NPK"), []byte("THIRD-PARTY-DATA"))
	m := baseManifest(pack)
	m.Mounts = []Mount{
		{Kind: KindFileAdd, Target: "Fonts/Extra.NPK", Source: "res/Extra.NPK",
			Size: int64(len("ADDED-NPK-DATA")), SHA256: mustSHA(t, []byte("ADDED-NPK-DATA"))},
		{Kind: KindFileRepl, Target: "Fonts/Old.ttf", Source: "res/New.ttf",
			Size: int64(len("NEW-FONT-DATA")), SHA256: mustSHA(t, []byte("NEW-FONT-DATA"))},
	}
	dir := t.TempDir()
	writeManifest(t, dir, m)
	m = manifestForAPI(t, dir)
	if _, err := Install(client, m, &Options{}); err == nil {
		t.Fatal("目标已存在且内容不同时应拒绝安装")
	}
	// 全有或全无：冲突存在时，无冲突的步骤也不许动。
	if got := fileContent(t, filepath.Join(client, "Fonts", "Old.ttf")); got != "ORIGINAL-FONT-DATA" {
		t.Fatalf("冲突时不应动其它文件：%q", got)
	}
}

func TestCrossModConflictRejected(t *testing.T) {
	client, pack := newFixture(t)
	dirA := t.TempDir()
	dirB := t.TempDir()
	ma := baseManifest(pack)
	ma.ID = "mod.a"
	ma.Mounts = []Mount{{Kind: KindFileAdd, Target: "Fonts/Own.a", Source: "res/Extra.NPK",
		Size: int64(len("ADDED-NPK-DATA")), SHA256: mustSHA(t, []byte("ADDED-NPK-DATA"))}}
	mb := baseManifest(pack)
	mb.ID = "mod.b"
	mb.Mounts = []Mount{{Kind: KindFileAdd, Target: "Fonts/Own.a", Source: "res/Extra.NPK",
		Size: int64(len("ADDED-NPK-DATA")), SHA256: mustSHA(t, []byte("ADDED-NPK-DATA"))}}
	writeManifest(t, dirA, ma)
	writeManifest(t, dirB, mb)
	ma = manifestForAPI(t, dirA)
	mb = manifestForAPI(t, dirB)
	if _, err := Install(client, ma, &Options{}); err != nil {
		t.Fatalf("mod.a 安装失败：%v", err)
	}
	if _, err := Install(client, mb, &Options{}); err == nil {
		t.Fatal("跨 mod 同目标应冲突拒绝")
	}
}

// TestExePatchIgnoresSourceHashDeclaration：sourceSHA256 在 2026-10-06 之后只是**可选声明**。
//
// 两件事一起钉住：
//   - 现场整文件哈希与声明不同**不再是拒绝理由**（从前是"不认识的 EXE 一律拒绝"）；
//   - 真正拒绝的是"补丁点字节不符"（逐处 offset 的 before 校验），且被拒时不改字节。
func TestExePatchIgnoresSourceHashDeclaration(t *testing.T) {
	client, pack := newFixture(t)
	mustWrite(t, filepath.Join(client, "DFO.exe"), []byte("GAME-EXE-BYTES"))
	m := baseManifest(pack)
	m.Permissions = append(m.Permissions, PermExePatch)
	m.Mounts = []Mount{{
		Kind: KindExePatch, Target: "DFO.exe",
		SourceSHA256: mustSHA(t, []byte("PRISTINE-EXE")), // 与现场不同：从前会被门拒绝
		// 偏移 8 起现场是 "-BYT"，与 before 的 "-EXE" 不符 —— 这才是该拒绝的那一类。
		Patches: []BytePatch{{Offset: 8, Before: "2d455845", After: "41424321"}},
	}}
	dir := t.TempDir()
	writeManifest(t, dir, m)
	m = manifestForAPI(t, dir)
	if _, err := Install(client, m, &Options{}); err == nil {
		t.Fatal("补丁点字节不符时必须拒绝")
	} else if !strings.Contains(err.Error(), "前置字节不符") {
		t.Fatalf("拒绝理由应当是逐字节校验（而不是整文件哈希门），实际：%v", err)
	}
	if got := fileContent(t, filepath.Join(client, "DFO.exe")); got != "GAME-EXE-BYTES" {
		t.Fatalf("被拒的补丁不应改字节：%q", got)
	}
	// 换成补丁点字节能对上的现场：即便整文件哈希仍与声明不同，也必须装上、并能原样还原。
	mustWrite(t, filepath.Join(client, "DFO.exe"), []byte("PRISTINE-EXE"))
	if _, err := Install(client, m, &Options{}); err != nil {
		t.Fatalf("声明哈希与现场不同不该再阻断安装：%v", err)
	}
	if got := fileContent(t, filepath.Join(client, "DFO.exe")); got != "PRISTINEABC!" {
		t.Fatalf("补丁未生效或错位：%q", got)
	}
	if _, err := Uninstall(client, m.ID, &Options{}); err != nil {
		t.Fatalf("uninstall：%v", err)
	}
	if got := fileContent(t, filepath.Join(client, "DFO.exe")); got != "PRISTINE-EXE" {
		t.Fatalf("补丁未还原：%q", got)
	}
}

// TestJournalRecovery 模拟"日志已落盘、文件未改完"的中断态：
// replace 条目已有日志但现场还是原版 → 卸载应视为原状并正常清理；
// add 现场与清单一致但无日志 → 重装应识别为已应用（自愈）。
func TestJournalRecovery(t *testing.T) {
	client, pack := newFixture(t)
	dir := t.TempDir()
	m := baseManifest(pack)
	m.Mounts = []Mount{
		{Kind: KindFileRepl, Target: "Fonts/Old.ttf", Source: "res/New.ttf",
			Size: int64(len("NEW-FONT-DATA")), SHA256: mustSHA(t, []byte("NEW-FONT-DATA"))},
	}
	writeManifest(t, dir, m)
	m = manifestForAPI(t, dir)

	// 伪造中断态：手工构造注册表条目（日志先行、现场未动）。
	reg, err := LoadRegistry(client)
	if err != nil {
		t.Fatal(err)
	}
	rec := ModRecord{ID: m.ID, Name: m.Name, ManifestSHA256: m.ManifestSHA(),
		RequiresSnapshot: m.Requires}
	originalSHA := mustSHA(t, []byte("ORIGINAL-FONT-DATA"))
	reg.Mods = append(reg.Mods, rec)
	reg.find(m.ID).Entries = append(reg.find(m.ID).Entries, Entry{
		Kind: KindFileRepl, Target: "Fonts/Old.ttf", Backup: "backups/" + m.ID + "/Fonts/Old.ttf",
		OriginalSHA256: originalSHA, InstalledSHA256: mustSHA(t, []byte("NEW-FONT-DATA")),
	})
	mustWrite(t, filepath.Join(StateRoot(client), "backups", m.ID, "Fonts", "Old.ttf"),
		[]byte("ORIGINAL-FONT-DATA"))
	saveRegistryClient(t, client, reg)

	if _, err := Uninstall(client, m.ID, &Options{}); err != nil {
		t.Fatalf("中断态卸载失败：%v", err)
	}
	if got := fileContent(t, filepath.Join(client, "Fonts", "Old.ttf")); got != "ORIGINAL-FONT-DATA" {
		t.Fatalf("中断态还原后应仍为原版：%q", got)
	}

	// add 自愈：现场与清单一致但注册表为空 → 安装应全部 already。
	reg2, err := LoadRegistry(client)
	if err != nil {
		t.Fatal(err)
	}
	if len(reg2.Mods) != 0 {
		t.Fatalf("卸载后注册表应为空")
	}
	mustWrite(t, filepath.Join(client, "Fonts", "Extra.NPK"), []byte("ADDED-NPK-DATA"))
	m2 := baseManifest(pack)
	m2.Mounts = []Mount{{Kind: KindFileAdd, Target: "Fonts/Extra.NPK", Source: "res/Extra.NPK",
		Size: int64(len("ADDED-NPK-DATA")), SHA256: mustSHA(t, []byte("ADDED-NPK-DATA"))}}
	dir2 := t.TempDir()
	writeManifest(t, dir2, m2)
	m2 = manifestForAPI(t, dir2)
	res, err := Install(client, m2, &Options{})
	if err != nil {
		t.Fatalf("自愈安装失败：%v", err)
	}
	if res.Already != 1 || res.Applied != 0 {
		t.Fatalf("现场一致应识别为 already，got %+v", res)
	}
}

func TestScriptStepTouchAndRestore(t *testing.T) {
	client, pack := newFixture(t)
	pwsh := FindPwsh(client)
	if pwsh == "" {
		t.Skip("未找到 pwsh，跳过脚本步骤测试")
	}
	// 被 script touch 的文件：先存在一个"原版"。
	mustWrite(t, filepath.Join(client, "ImagePacks2", "NpkIndex.etc"), []byte("OLD-INDEX"))
	// 包内脚本：直接改写 {client} 里的 touches 目标。
	script := `Set-Content -LiteralPath (Join-Path $env:MODKIT_TEST_CLIENT 'ImagePacks2\NpkIndex.etc') -Value 'NEW-INDEX' -NoNewline
`
	mustWrite(t, filepath.Join(pack, "touch.ps1"), []byte(script))
	m := baseManifest(pack)
	m.Permissions = append(m.Permissions, PermExecScript)
	m.Mounts = []Mount{{
		Kind: KindScriptRun, Engine: "pwsh", Script: "touch.ps1", Work: "index",
		Args: []string{"{client}"}, Touches: []string{"ImagePacks2/NpkIndex.etc"},
		Produces: []string{"ImagePacks2/NpkIndex.etc"}, Note: "测试脚本",
	}}
	dir := t.TempDir()
	writeManifest(t, dir, m)
	m = manifestForAPI(t, dir)
	t.Setenv("MODKIT_TEST_CLIENT", client)
	if _, err := Install(client, m, &Options{Pwsh: pwsh, Timeout: 2 * time.Minute}); err != nil {
		t.Fatalf("script install：%v", err)
	}
	if got := fileContent(t, filepath.Join(client, "ImagePacks2", "NpkIndex.etc")); got != "NEW-INDEX" {
		t.Fatalf("脚本未生效：%q", got)
	}
	if _, err := Uninstall(client, m.ID, &Options{}); err != nil {
		t.Fatalf("script uninstall：%v", err)
	}
	if got := fileContent(t, filepath.Join(client, "ImagePacks2", "NpkIndex.etc")); got != "OLD-INDEX" {
		t.Fatalf("touches 未还原：%q", got)
	}
}

func TestValidateRejectsPathEscape(t *testing.T) {
	client, pack := newFixture(t)
	m := baseManifest(pack)
	m.Mounts = []Mount{{Kind: KindFileAdd, Target: "../escape.txt", Source: "res/Extra.NPK",
		Size: int64(len("ADDED-NPK-DATA")), SHA256: mustSHA(t, []byte("ADDED-NPK-DATA"))}}
	dir := t.TempDir()
	writeManifest(t, dir, m)
	if _, err := LoadManifest(dir); err == nil {
		t.Fatal(".. 路径应被拒绝")
	}
	_ = client
}

func saveRegistryClient(t *testing.T, client string, reg *Registry) {
	t.Helper()
	if err := saveRegistry(client, reg); err != nil {
		t.Fatal(err)
	}
}
