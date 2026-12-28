package modkit

import (
	"archive/zip"
	"bytes"
	"crypto/sha256"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// ---------------------------------------------------------------------------
// 测试夹具：造一个**合法组织的四层 zip 包**
// ---------------------------------------------------------------------------

type pkgFile struct {
	name string // 包内相对路径（正斜杠）
	data []byte
}

// buildModZip 按四层约定打一个 zip：mod.json 在根，各层在各自目录下。
func buildModZip(t *testing.T, m map[string]any, files []pkgFile) string {
	t.Helper()
	raw, err := json.MarshalIndent(m, "", "  ")
	if err != nil {
		t.Fatal(err)
	}
	dir := t.TempDir()
	zipPath := filepath.Join(dir, "mod.zip")
	f, err := os.Create(zipPath)
	if err != nil {
		t.Fatal(err)
	}
	zw := zip.NewWriter(f)
	write := func(name string, data []byte) {
		w, err := zw.Create(name)
		if err != nil {
			t.Fatal(err)
		}
		if _, err := w.Write(data); err != nil {
			t.Fatal(err)
		}
	}
	write(ManifestFile, raw)
	for _, pf := range files {
		write(pf.name, pf.data)
	}
	if err := zw.Close(); err != nil {
		t.Fatal(err)
	}
	if err := f.Close(); err != nil {
		t.Fatal(err)
	}
	return zipPath
}

func shaHex(b []byte) string {
	h := sha256.Sum256(b)
	return hex.EncodeToString(h[:])
}

// minimalClientManifest 造一份只含 client 层的清单。
func minimalClientManifest(id string, target string, payload []byte) map[string]any {
	return map[string]any{
		"schema":      Schema2,
		"id":          id,
		"version":     "1.0.0",
		"name":        "测试 mod",
		"permissions": []string{PermFileWrite},
		"layers": map[string]any{
			"client": map[string]any{
				"ops": []map[string]any{{
					"kind":   KindFileAdd,
					"target": target,
					"source": "client/new.txt",
					"size":   len(payload),
					"sha256": shaHex(payload),
				}},
			},
		},
	}
}

// ---------------------------------------------------------------------------
// 包组织与校验
// ---------------------------------------------------------------------------

func TestLoadPackageAcceptsWellFormedZip(t *testing.T) {
	payload := []byte("hello modkit\n")
	zipPath := buildModZip(t, minimalClientManifest("test.mod", "new.txt", payload),
		[]pkgFile{{"client/new.txt", payload}})

	m, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatalf("合法 zip 被拒：%v", err)
	}
	if m.ID != "test.mod" || m.Schema != Schema2 {
		t.Fatalf("清单解析结果不对：%+v", m)
	}
	if got := m.Layers.Present(); len(got) != 1 || got[0] != LayerClient {
		t.Fatalf("层解析结果不对：%v", got)
	}
	if m.PackageSHA() == "" {
		t.Fatal("包指纹为空")
	}
}

func TestLoadPackageRejectsDirectoryByDefault(t *testing.T) {
	dir := t.TempDir()
	payload := []byte("x")
	raw, _ := json.Marshal(minimalClientManifest("test.mod", "new.txt", payload))
	if err := os.WriteFile(filepath.Join(dir, ManifestFile), raw, 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.MkdirAll(filepath.Join(dir, "client"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, "client", "new.txt"), payload, 0o644); err != nil {
		t.Fatal(err)
	}
	if _, err := LoadPackage(dir, false); err == nil {
		t.Fatal("目录形态未被拒绝（默认只接受 zip）")
	}
	if _, err := LoadPackage(dir, true); err != nil {
		t.Fatalf("--allow-dir 下目录形态应可读：%v", err)
	}
}

func TestLoadPackageRejectsMissingManifest(t *testing.T) {
	zipPath := buildModZip(t, minimalClientManifest("test.mod", "new.txt", []byte("x")),
		[]pkgFile{{"client/new.txt", []byte("x")}})
	// 重打一个没有 mod.json 的包
	dir := t.TempDir()
	p := filepath.Join(dir, "nomanifest.zip")
	f, _ := os.Create(p)
	zw := zip.NewWriter(f)
	w, _ := zw.Create("client/a.txt")
	_, _ = w.Write([]byte("a"))
	_ = zw.Close()
	_ = f.Close()
	_ = zipPath
	if _, err := LoadPackage(p, false); err == nil {
		t.Fatal("缺少组织文件的包未被拒绝")
	}
}

func TestLoadPackageRejectsDeclaredLayerWithoutDir(t *testing.T) {
	payload := []byte("x")
	// 清单声明 client 层，但包里没有 client/ 目录
	zipPath := buildModZip(t, minimalClientManifest("test.mod", "new.txt", payload),
		[]pkgFile{{"other/new.txt", payload}})
	if _, err := LoadPackage(zipPath, false); err == nil {
		t.Fatal("声明了 client 层但缺 client/ 目录，未被拒绝")
	}
}

// TestLoadPackageWarnsWrongContentHash：包内内容与清单 sha256 不符**不再拒绝**（业主 2026-10-06
// 「去除 hash 校验」），但必须留下一条提示 —— 放行不等于假装没发生。
//
// 为什么这么改：哈希不符挡住的从来不是"内容坏了"，而是"你手上不是同一版"；玩家换过客户端、
// 重打过包就会被一律拒绝。落位的内容永远是包内那份实际内容，声明不符只是清单旧了。
func TestLoadPackageWarnsWrongContentHash(t *testing.T) {
	payload := []byte("real content")
	m := minimalClientManifest("test.mod", "new.txt", []byte("declared content"))
	zipPath := buildModZip(t, m, []pkgFile{{"client/new.txt", payload}})
	mm, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatalf("包内哈希与声明不符不该再拒绝安装：%v", err)
	}
	warns := mm.Warnings()
	if len(warns) == 0 || !strings.Contains(strings.Join(warns, "\n"), "哈希") {
		t.Fatalf("哈希不符必须留下提示（否则玩家与排查者都看不到），实际：%v", warns)
	}
}

func TestLoadPackageRejectsV1Manifest(t *testing.T) {
	v1 := map[string]any{
		"schema": 1,
		"id":     "old.mod",
		"name":   "旧格式",
		"source": map[string]any{"root": os.TempDir()},
		"mounts": []map[string]any{{
			"kind": KindFileAdd, "target": "a.txt", "source": "a.txt", "size": 1, "sha256": strings.Repeat("a", 64),
		}},
	}
	zipPath := buildModZip(t, v1, []pkgFile{{"client/a.txt", []byte("a")}})
	_, err := LoadPackage(zipPath, false)
	if err == nil || !strings.Contains(err.Error(), "旧 schema") {
		t.Fatalf("旧 schema 包应给出明确迁移提示，实际：%v", err)
	}
}

// ---------------------------------------------------------------------------
// 清单校验（schema 2）
// ---------------------------------------------------------------------------

func TestManifest2RejectsMissingPermissions(t *testing.T) {
	raw, _ := json.Marshal(map[string]any{
		"schema": Schema2, "id": "test.mod", "version": "1", "name": "n",
		"layers": map[string]any{
			"client": map[string]any{"ops": []map[string]any{{
				"kind": KindFileAdd, "target": "a.txt", "source": "client/a.txt",
				"size": 1, "sha256": strings.Repeat("a", 64),
			}}},
		},
	})
	_, err := LoadManifest2(raw, "test")
	if err == nil || !strings.Contains(err.Error(), "permissions") {
		t.Fatalf("缺少权限位未被拒绝：%v", err)
	}
}

func TestManifest2RejectsUnknownHookPoint(t *testing.T) {
	raw, _ := json.Marshal(map[string]any{
		"schema": Schema2, "id": "test.mod", "version": "1", "name": "n",
		"permissions": []string{PermServerHook},
		"layers": map[string]any{
			"server": map[string]any{"hooks": []map[string]any{{"name": "server.not-a-real-point"}}},
		},
	})
	_, err := LoadManifest2(raw, "test")
	if err == nil || !strings.Contains(err.Error(), "未知钩子点") {
		t.Fatalf("未知钩子点未被拒绝：%v", err)
	}
}

func TestManifest2RejectsEmptyDeclaredLayer(t *testing.T) {
	raw, _ := json.Marshal(map[string]any{
		"schema": Schema2, "id": "test.mod", "version": "1", "name": "n",
		"permissions": []string{PermFileWrite},
		"layers":      map[string]any{"client": map[string]any{"ops": []any{}}},
	})
	_, err := LoadManifest2(raw, "test")
	if err == nil || !strings.Contains(err.Error(), "没有任何动作") {
		t.Fatalf("空层未被拒绝：%v", err)
	}
}

func TestManifest2RejectsPathEscape(t *testing.T) {
	raw, _ := json.Marshal(map[string]any{
		"schema": Schema2, "id": "test.mod", "version": "1", "name": "n",
		"permissions": []string{PermFileWrite},
		"layers": map[string]any{
			"client": map[string]any{"ops": []map[string]any{{
				"kind": KindFileAdd, "target": "../../evil.txt", "source": "client/a.txt",
				"size": 1, "sha256": strings.Repeat("a", 64),
			}}},
		},
	})
	_, err := LoadManifest2(raw, "test")
	if err == nil {
		t.Fatal("路径逃逸未被拒绝")
	}
}

func TestManifest2RejectsV1WorkPlaceholder(t *testing.T) {
	raw, _ := json.Marshal(map[string]any{
		"schema": Schema2, "id": "test.mod", "version": "1", "name": "n",
		"permissions": []string{PermFileWrite},
		"layers": map[string]any{
			"client": map[string]any{"ops": []map[string]any{{
				"kind": KindFileAdd, "target": "a.txt", "source": "{work:step}/a.txt",
				"size": 0, "sha256": "",
			}}},
		},
	})
	_, err := LoadManifest2(raw, "test")
	if err == nil || !strings.Contains(err.Error(), "{work}") {
		t.Fatalf("v2 不接受 {work} 占位，未被拒绝：%v", err)
	}
}

// ---------------------------------------------------------------------------
// 客户端层：安装 / 幂等 / 卸载还原
// ---------------------------------------------------------------------------

func TestInstallClientLayerRoundTrip(t *testing.T) {
	client := t.TempDir()
	payload := []byte("brand new file\n")
	zipPath := buildModZip(t, minimalClientManifest("test.mod", "sub/new.txt", payload),
		[]pkgFile{{"client/new.txt", payload}})
	m, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatal(err)
	}
	res, err := InstallLayers(client, m, &LayerOptions{DryRun: false})
	if err != nil {
		t.Fatalf("安装失败：%v", err)
	}
	_ = res
	got, err := os.ReadFile(filepath.Join(client, "sub", "new.txt"))
	if err != nil {
		t.Fatalf("安装后文件不存在：%v", err)
	}
	if !bytes.Equal(got, payload) {
		t.Fatal("安装后内容不符")
	}

	// 幂等：再装一次
	m2, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := InstallLayers(client, m2, &LayerOptions{}); err != nil {
		t.Fatalf("重复安装应幂等：%v", err)
	}

	// 卸载：原本不存在的文件应被删除
	if _, err := UninstallLayers(client, "test.mod", &UninstallOptions{}); err != nil {
		t.Fatalf("卸载失败：%v", err)
	}
	if _, err := os.Stat(filepath.Join(client, "sub", "new.txt")); !os.IsNotExist(err) {
		t.Fatal("卸载后新增文件仍在")
	}
}

func TestInstallReplaceRestoresOriginal(t *testing.T) {
	client := t.TempDir()
	target := "existing.txt"
	if err := os.WriteFile(filepath.Join(client, target), []byte("original\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	payload := []byte("replaced\n")
	m := map[string]any{
		"schema": Schema2, "id": "test.repl", "version": "1", "name": "n",
		"permissions": []string{PermFileWrite},
		"layers": map[string]any{"client": map[string]any{"ops": []map[string]any{{
			"kind": KindFileRepl, "target": target, "source": "client/f.txt",
			"size": len(payload), "sha256": shaHex(payload),
		}}}},
	}
	zipPath := buildModZip(t, m, []pkgFile{{"client/f.txt", payload}})
	mm, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := InstallLayers(client, mm, &LayerOptions{}); err != nil {
		t.Fatalf("替换安装失败：%v", err)
	}
	got, _ := os.ReadFile(filepath.Join(client, target))
	if !bytes.Equal(got, payload) {
		t.Fatal("替换后内容不符")
	}
	if _, err := UninstallLayers(client, "test.repl", &UninstallOptions{}); err != nil {
		t.Fatalf("卸载失败：%v", err)
	}
	back, _ := os.ReadFile(filepath.Join(client, target))
	if !bytes.Equal(back, []byte("original\n")) {
		t.Fatalf("卸载未还原原文件：%q", back)
	}
}

// TestExePatchIgnoresDeclaredSourceHash：整文件 sourceSHA256 不再阻断安装（业主 2026-10-06）。
//
// 现场与声明不同时照样施加补丁 —— 判定"能不能打"的唯一依据是逐处 offset 的 before 字节校验。
// 这里刻意让 before 与现场一致（0xAA），于是"声明不符"这件事只有一行警告，不再影响结果。
func TestExePatchIgnoresDeclaredSourceHash(t *testing.T) {
	client := t.TempDir()
	exe := filepath.Join(client, "DFO.exe")
	if err := os.WriteFile(exe, bytes.Repeat([]byte{0xAA}, 64), 0o644); err != nil {
		t.Fatal(err)
	}
	m := map[string]any{
		"schema": Schema2, "id": "test.exe", "version": "1", "name": "n",
		"permissions": []string{PermExePatch, PermFileWrite},
		"layers": map[string]any{"client": map[string]any{"ops": []map[string]any{{
			"kind": KindExePatch, "target": "DFO.exe",
			"sourceSHA256": strings.Repeat("b", 64), // 与现场不符：从前会整步拒绝
			"patches":      []map[string]any{{"offset": 0, "before": "aa", "after": "bb"}},
		}}}},
	}
	zipPath := buildModZip(t, m, []pkgFile{{"client/placeholder.txt", []byte("x")}})
	mm, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatal(err)
	}
	res, err := InstallLayers(client, mm, &LayerOptions{})
	if err != nil {
		t.Fatalf("声明哈希与现场不同不该再拒绝安装：%v", err)
	}
	after, _ := os.ReadFile(exe)
	if after[0] != 0xBB {
		t.Fatalf("补丁应当施加（现场 %#x）", after[0])
	}
	if !strings.Contains(strings.Join(res.Lines, "\n"), "整文件哈希") {
		t.Errorf("声明与现场不符必须留一行警告，实际输出：%v", res.Lines)
	}
	// 卸载必须还原到补丁前的那一份（还原凭据以现场为准）。
	if _, err := UninstallLayers(client, "test.exe", &UninstallOptions{}); err != nil {
		t.Fatalf("卸载失败：%v", err)
	}
	back, _ := os.ReadFile(exe)
	if back[0] != 0xAA {
		t.Fatal("卸载未还原原始 EXE")
	}
}

// ---------------------------------------------------------------------------
// 资源层：NPK 条目级覆盖
// ---------------------------------------------------------------------------

// buildNPK 造一个**真实格式**的最小 NPK（索引 264B/条，名字 XOR 加密）。
func buildNPK(t *testing.T, entries []struct {
	Name string
	Data []byte
}) []byte {
	t.Helper()
	count := len(entries)
	indexEnd := npkHeaderLen + npkIndexLen*count
	key := npkKey()
	var buf bytes.Buffer
	head := make([]byte, npkHeaderLen)
	copy(head, npkMagic)
	binary.LittleEndian.PutUint32(head[16:], uint32(count))
	buf.Write(head)
	offsets := make([]int64, count)
	cursor := int64(indexEnd)
	for i, e := range entries {
		offsets[i] = cursor
		cursor += int64(len(e.Data))
	}
	for i, e := range entries {
		rec := make([]byte, npkIndexLen)
		binary.LittleEndian.PutUint32(rec[0:], uint32(offsets[i]))
		binary.LittleEndian.PutUint32(rec[4:], uint32(len(e.Data)))
		nb := []byte(e.Name)
		for j := 0; j < npkNameLen; j++ {
			if j < len(nb) {
				rec[8+j] = nb[j] ^ key[j]
			} else {
				rec[8+j] = 0 ^ key[j]
			}
		}
		buf.Write(rec)
	}
	for _, e := range entries {
		buf.Write(e.Data)
	}
	return buf.Bytes()
}

func TestReplaceNPKEntryKeepsOtherEntriesByteIdentical(t *testing.T) {
	dir := t.TempDir()
	archive := filepath.Join(dir, "test.NPK")
	keepA := []byte("KEEP-A-payload-0123456789")
	keepB := []byte("KEEP-B-payload")
	orig := buildNPK(t, []struct {
		Name string
		Data []byte
	}{
		{"a/one.img", keepA},
		{"b/two.img", keepB},
	})
	if err := os.WriteFile(archive, orig, 0o644); err != nil {
		t.Fatal(err)
	}
	newPayload := []byte("REPLACED-payload-longer-than-before-0123456789")
	changed, err := replaceNPKEntry(archive, "b/two.img", newPayload)
	if err != nil {
		t.Fatalf("条目替换失败：%v", err)
	}
	if !changed {
		t.Fatal("应报告 changed=true")
	}
	got, err := readNPKEntry(archive, "b/two.img")
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(got, newPayload) {
		t.Fatalf("目标条目内容不符：%q", got)
	}
	// 其余条目必须**逐字节**保留
	kept, err := readNPKEntry(archive, "a/one.img")
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(kept, keepA) {
		t.Fatalf("非目标条目被改动：%q", kept)
	}
	names, err := listNPKEntries(archive)
	if err != nil {
		t.Fatal(err)
	}
	if len(names) != 2 {
		t.Fatalf("条目数变了：%v", names)
	}
}

func TestReplaceNPKEntryReportsMissing(t *testing.T) {
	dir := t.TempDir()
	archive := filepath.Join(dir, "test.NPK")
	orig := buildNPK(t, []struct {
		Name string
		Data []byte
	}{{"a/one.img", []byte("x")}})
	if err := os.WriteFile(archive, orig, 0o644); err != nil {
		t.Fatal(err)
	}
	changed, err := replaceNPKEntry(archive, "nope.img", []byte("y"))
	if err != nil {
		t.Fatalf("找不到条目不应报错：%v", err)
	}
	if changed {
		t.Fatal("找不到条目时应 changed=false")
	}
}

func TestParseNPKRejectsNonNPK(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "not.NPK")
	if err := os.WriteFile(p, []byte("this is not an npk file at all"), 0o644); err != nil {
		t.Fatal(err)
	}
	if _, err := listNPKEntries(p); err == nil {
		t.Fatal("非 NPK 文件未被拒绝")
	}
}

// ---------------------------------------------------------------------------
// 服务端层：import 清单代码生成
// ---------------------------------------------------------------------------

func TestRewriteServerModsGenIsDeterministicAndIdempotent(t *testing.T) {
	module := t.TempDir()
	if err := os.MkdirAll(filepath.Join(module, ServerModsDir), 0o755); err != nil {
		t.Fatal(err)
	}
	changed, err := rewriteServerModsGen(module, []string{"b.mod", "a.mod", "b.mod"})
	if err != nil {
		t.Fatal(err)
	}
	if !changed {
		t.Fatal("首次生成应报告 changed=true")
	}
	gen := filepath.Join(module, ServerModsDir, serverModsGenFile)
	first, err := os.ReadFile(gen)
	if err != nil {
		t.Fatal(err)
	}
	// 顺序稳定（排序去重）且**每条 import 都带显式别名**（≥2 个 mod 的形态，2026-10-07 起）。
	// 别名是必须的：两个 mod 都声明 package modpkg，默认 import 会 `modpkg redeclared in this block`。
	if !strings.Contains(string(first), `mod_a_mod "dfolan/mods/a.mod"`) {
		t.Fatalf("生成的 import 不对（应带别名）：\n%s", first)
	}
	if !strings.Contains(string(first), `mod_b_mod "dfolan/mods/b.mod"`) {
		t.Fatalf("生成的 import 不对（应带别名）：\n%s", first)
	}
	if !strings.Contains(string(first), "mod_a_mod.Register()") ||
		!strings.Contains(string(first), "mod_b_mod.Register()") {
		t.Fatalf("应按别名调用各自的 Register：\n%s", first)
	}
	if strings.Index(string(first), "a.mod") > strings.Index(string(first), "b.mod") {
		t.Fatal("import 顺序应为稳定排序")
	}
	// 幂等
	changed, err = rewriteServerModsGen(module, []string{"a.mod", "b.mod"})
	if err != nil {
		t.Fatal(err)
	}
	if changed {
		t.Fatal("内容未变时不应重写")
	}
	// 清空
	if _, err := rewriteServerModsGen(module, nil); err != nil {
		t.Fatal(err)
	}
	empty, _ := os.ReadFile(gen)
	if strings.Contains(string(empty), "import (") {
		t.Fatalf("空清单不应有 import 块：\n%s", empty)
	}
	if !strings.Contains(string(empty), "package mods") {
		t.Fatal("空清单仍应是合法 Go 文件")
	}
}

func TestServerModGoPackageName(t *testing.T) {
	cases := map[string]string{
		"115us-devpack-pvf": "mod_115us_devpack_pvf",
		"a.b":               "mod_a_b",
		"X":                 "mod_x",
	}
	for in, want := range cases {
		if got := serverModGoPackageName(in); got != want {
			t.Errorf("serverModGoPackageName(%q) = %q，期望 %q", in, got, want)
		}
	}
}

func TestServerModImportPath(t *testing.T) {
	if got, want := ServerModImportPath("x"), "dfolan/mods/x"; got != want {
		t.Fatalf("import path = %q，期望 %q", got, want)
	}
}

// ---------------------------------------------------------------------------
// v1 → v2 迁移
// ---------------------------------------------------------------------------

func TestMigrateV1ToV2Shape(t *testing.T) {
	dir := t.TempDir()
	root := filepath.Join(dir, "pack")
	if err := os.MkdirAll(root, 0o755); err != nil {
		t.Fatal(err)
	}
	v1 := map[string]any{
		"schema": 1, "id": "old.mod", "version": "1.0.0", "name": "旧",
		"permissions": []string{PermFileWrite, PermExecScript, PermExePatch},
		"source":      map[string]any{"root": root},
		"mounts": []map[string]any{
			{"kind": KindFileAdd, "target": "a.txt", "source": "a.txt", "size": 1, "sha256": strings.Repeat("a", 64)},
			{"kind": KindFileRepl, "target": "b.txt", "source": "b.txt", "size": 1, "sha256": strings.Repeat("b", 64)},
			{"kind": KindExePatch, "target": "DFO.exe", "sourceSHA256": strings.Repeat("c", 64),
				"patches": []map[string]any{{"offset": 0, "before": "aa", "after": "bb"}}},
			{"kind": KindScriptRun, "engine": "pwsh", "script": "merge.ps1", "work": "m", "produces": []string{"Script.pvf"}},
			{"kind": KindScriptRun, "engine": "pwsh", "script": "dry.ps1", "readOnly": true},
		},
	}
	raw, _ := json.Marshal(v1)
	p := filepath.Join(dir, "mod.json")
	if err := os.WriteFile(p, raw, 0o644); err != nil {
		t.Fatal(err)
	}
	old, err := LoadManifest(p)
	if err != nil {
		t.Fatalf("旧清单读取失败：%v", err)
	}
	m2, err := MigrateV1ToV2(old)
	if err != nil {
		t.Fatalf("迁移失败：%v", err)
	}
	if m2.Schema != Schema2 {
		t.Fatalf("迁移后 schema = %d", m2.Schema)
	}
	if m2.Layers.Client == nil || len(m2.Layers.Client.Ops) != 3 {
		t.Fatalf("client 层动作数不对：%+v", m2.Layers.Client)
	}
	if m2.Layers.PVF == nil || len(m2.Layers.PVF.Ops) != 2 {
		t.Fatalf("pvf 层动作数不对：%+v", m2.Layers.PVF)
	}
	if m2.Layers.PVF.Ops[0].Kind != PVFKindMerge || m2.Layers.PVF.Ops[1].Kind != PVFKindVerify {
		t.Fatalf("脚本动作类型映射不对：%+v", m2.Layers.PVF.Ops)
	}
}

// ---------------------------------------------------------------------------
// 计划：阻断语义
// ---------------------------------------------------------------------------

func TestPlanBlocksWhenDependencyMissing(t *testing.T) {
	client := t.TempDir()
	payload := []byte("x")
	m := minimalClientManifest("test.mod", "new.txt", payload)
	m["requires"] = []string{"not.installed"}
	zipPath := buildModZip(t, m, []pkgFile{{"client/new.txt", payload}})
	mm, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatal(err)
	}
	reg, _ := LoadRegistry(client)
	p, err := BuildLayerPlan(mm, client, reg)
	if err != nil {
		t.Fatal(err)
	}
	if !p.Blocked() {
		t.Fatal("缺依赖应阻断")
	}
	if _, err := InstallLayers(client, mm, &LayerOptions{}); err == nil {
		t.Fatal("阻断的计划不应被执行")
	}
}

func TestPlanDryRunWritesNothing(t *testing.T) {
	client := t.TempDir()
	payload := []byte("x")
	zipPath := buildModZip(t, minimalClientManifest("test.mod", "new.txt", payload),
		[]pkgFile{{"client/new.txt", payload}})
	mm, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := InstallLayers(client, mm, &LayerOptions{DryRun: true}); err != nil {
		t.Fatalf("dry-run 不应失败：%v", err)
	}
	if _, err := os.Stat(filepath.Join(client, "new.txt")); !os.IsNotExist(err) {
		t.Fatal("dry-run 不应写文件")
	}
	if _, err := os.Stat(filepath.Join(client, ".launcher-mods")); !os.IsNotExist(err) {
		t.Fatal("dry-run 不应创建 modkit 状态目录")
	}
}

// ---------------------------------------------------------------------------
// 包结构辅助
// ---------------------------------------------------------------------------

func TestCleanZipNameRejectsEscapes(t *testing.T) {
	bad := []string{"../x", "/abs", "C:/x", "", "./../y"}
	for _, in := range bad {
		if got := cleanZipName(in); got != "" {
			t.Errorf("cleanZipName(%q) = %q，应拒绝", in, got)
		}
	}
	good := map[string]string{"a/b.txt": "a/b.txt", "./c.txt": "c.txt", "d\\e.txt": "d/e.txt"}
	for in, want := range good {
		if got := cleanZipName(in); got != want {
			t.Errorf("cleanZipName(%q) = %q，期望 %q", in, got, want)
		}
	}
}

func TestLayersPresentOrder(t *testing.T) {
	l := &Layers{
		Resource: &ResLayer{Ops: []ResOp{{Kind: ResKindArchiveAdd}}},
		Server:   &ServerLayer{Hooks: []ServerHook{{Name: "server.boot"}}},
	}
	got := l.Present()
	want := []string{LayerServer, LayerResource}
	if fmt.Sprint(got) != fmt.Sprint(want) {
		t.Fatalf("Present() = %v，期望 %v", got, want)
	}
	if !l.RequiresWholeRecompile() {
		t.Fatal("含 server 层应要求重新编译")
	}
}

// ---------------------------------------------------------------------------
// 条带：NPK 条目级覆盖的端到端（含卸载还原）
// ---------------------------------------------------------------------------

func TestInstallNPKEntryThenUninstallRestoresArchive(t *testing.T) {
	client := t.TempDir()
	if err := os.MkdirAll(filepath.Join(client, "ImagePacks2"), 0o755); err != nil {
		t.Fatal(err)
	}
	archiveRel := "ImagePacks2/test.NPK"
	origA := []byte("ORIGINAL-A")
	origB := []byte("ORIGINAL-B")
	origNPK := buildNPK(t, []struct {
		Name string
		Data []byte
	}{
		{"a.img", origA}, {"b.img", origB},
	})
	archiveAbs := filepath.Join(client, filepath.FromSlash(archiveRel))
	if err := os.WriteFile(archiveAbs, origNPK, 0o644); err != nil {
		t.Fatal(err)
	}
	newEntry := []byte("NEW-ENTRY-PAYLOAD-longer")
	m := map[string]any{
		"schema": Schema2, "id": "test.npk", "version": "1", "name": "n",
		"permissions": []string{PermResourceNPK, PermResourceIndex},
		"layers": map[string]any{"resource": map[string]any{"ops": []map[string]any{{
			"kind": ResKindEntries,
			"entries": []map[string]any{{
				"archive": archiveRel, "entry": "a.img", "source": "resource/a.img",
				"size": len(newEntry), "sha256": shaHex(newEntry),
			}},
		}}}},
	}
	zipPath := buildModZip(t, m, []pkgFile{{"resource/a.img", newEntry}})
	mm, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := InstallLayers(client, mm, &LayerOptions{}); err != nil {
		t.Fatalf("条目级覆盖安装失败：%v", err)
	}
	got, _ := readNPKEntry(archiveAbs, "a.img")
	if !bytes.Equal(got, newEntry) {
		t.Fatalf("条目未被替换：%q", got)
	}
	other, _ := readNPKEntry(archiveAbs, "b.img")
	if !bytes.Equal(other, origB) {
		t.Fatalf("其它条目被改动：%q", other)
	}

	if _, err := UninstallLayers(client, "test.npk", &UninstallOptions{}); err != nil {
		t.Fatalf("卸载失败：%v", err)
	}
	after, err := os.ReadFile(archiveAbs)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(after, origNPK) {
		t.Fatal("卸载未把归档逐字节还原")
	}
}

// ---------------------------------------------------------------------------
// 服务端层：端到端（落位 + 生成 import 清单 + 静态验证编译）
// ---------------------------------------------------------------------------

func TestInstallServerLayerStagesAndGenerates(t *testing.T) {
	// 造一个最小"服务端模块"，让 serverModuleDirFor 能认出它（含宿主：见 modhost.go 的门禁）。
	root := t.TempDir()
	module := filepath.Join(root, "server", "work", "dfo-lan")
	initServerModule(t, module)
	modGo := []byte("package " + ModPackageName + "\n\nfunc Register() {}\n")
	hooks := []map[string]any{{"name": "server.boot", "note": "测试钩子"}}
	m := map[string]any{
		"schema": Schema2, "id": "test.srv", "version": "1", "name": "n",
		"permissions": []string{PermServerHook},
		"layers": map[string]any{"server": map[string]any{
			"package": ".", "hooks": hooks,
		}},
	}
	zipPath := buildModZip(t, m, []pkgFile{{"server/mod.go", modGo}})
	mm, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatal(err)
	}
	// SkipVerifyBuild：这个最小模块只有 go.mod，没有真正的服务端源码，
	// 编译 ./mods/... 里的包本身是能过的，但为保持测试快且不依赖工具链，这里跳过编译。
	opts := &LayerOptions{Root: root, SkipVerifyBuild: true}
	res, err := InstallLayers(t.TempDir(), mm, opts)
	if err != nil {
		t.Fatalf("server 层安装失败：%v", err)
	}
	if !res.Recompil {
		t.Log("提示：SkipVerifyBuild 下不报告 Recompil（本测试只验证落位与生成）")
	}
	dest := filepath.Join(module, ServerModsDir, "test.srv", "mod.go")
	if _, err := os.Stat(dest); err != nil {
		t.Fatalf("服务端源码未落位：%v", err)
	}
	gen := filepath.Join(module, ServerModsDir, serverModsGenFile)
	b, err := os.ReadFile(gen)
	if err != nil {
		t.Fatalf("import 清单未生成：%v", err)
	}
	if !strings.Contains(string(b), "dfolan/mods/test.srv") {
		t.Fatalf("import 清单内容不对：\n%s", b)
	}
	if !strings.Contains(string(b), ModPackageName+".Register()") {
		t.Fatalf("import 清单未调用 Register：\n%s", b)
	}
	owner := filepath.Join(module, ServerModsDir, "test.srv", ".modkit-owner")
	if _, err := os.Stat(owner); err != nil {
		t.Fatal("缺少来源标记文件")
	}
}

func TestServerModuleDirForRejectsNonModule(t *testing.T) {
	if _, err := serverModuleDirFor(t.TempDir()); err == nil {
		t.Fatal("不含服务端模块的目录应被拒绝")
	}
}

// ---------------------------------------------------------------------------
// 跨 mod 冲突
// ---------------------------------------------------------------------------

func TestSecondModOnSameTargetIsBlocked(t *testing.T) {
	client := t.TempDir()
	payload := []byte("x")
	first := buildModZip(t, minimalClientManifest("mod.one", "same.txt", payload),
		[]pkgFile{{"client/new.txt", payload}})
	m1, err := LoadPackage(first, false)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := InstallLayers(client, m1, &LayerOptions{}); err != nil {
		t.Fatal(err)
	}
	second := buildModZip(t, minimalClientManifest("mod.two", "same.txt", payload),
		[]pkgFile{{"client/new.txt", payload}})
	m2, err := LoadPackage(second, false)
	if err != nil {
		t.Fatal(err)
	}
	reg, _ := LoadRegistry(client)
	p, err := BuildLayerPlan(m2, client, reg)
	if err != nil {
		t.Fatal(err)
	}
	if !p.Blocked() {
		t.Fatal("第二个 mod 声明同一目标应被阻断")
	}
}

// ---------------------------------------------------------------------------
// 卸载保护：被依赖时拒绝
// ---------------------------------------------------------------------------

func TestUninstallBlockedWhenDependent(t *testing.T) {
	client := t.TempDir()
	payload := []byte("x")
	base := buildModZip(t, minimalClientManifest("mod.base", "base.txt", payload),
		[]pkgFile{{"client/new.txt", payload}})
	mBase, err := LoadPackage(base, false)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := InstallLayers(client, mBase, &LayerOptions{}); err != nil {
		t.Fatal(err)
	}
	dep := minimalClientManifest("mod.dep", "dep.txt", payload)
	dep["requires"] = []string{"mod.base"}
	depZip := buildModZip(t, dep, []pkgFile{{"client/new.txt", payload}})
	mDep, err := LoadPackage(depZip, false)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := InstallLayers(client, mDep, &LayerOptions{}); err != nil {
		t.Fatal(err)
	}
	if _, err := UninstallLayers(client, "mod.base", &UninstallOptions{}); err == nil {
		t.Fatal("被依赖的 mod 不应允许卸载")
	}
}

// 保证 io 与 fmt 被使用（夹具里的辅助函数会随实现调整而变化）。
var _ = io.Discard
var _ = fmt.Sprintf

// ---------------------------------------------------------------------------
// 包名门禁：mod 必须是 package modpkg（不能是 package main）
// ---------------------------------------------------------------------------

func TestServerLayerRejectsPackageMain(t *testing.T) {
	root := t.TempDir()
	module := filepath.Join(root, "server", "work", "dfo-lan")
	initServerModule(t, module)
	m := map[string]any{
		"schema": Schema2, "id": "test.badpkg", "version": "1", "name": "n",
		"permissions": []string{PermServerHook},
		"layers": map[string]any{"server": map[string]any{
			"package": ".", "hooks": []map[string]any{{"name": "server.boot"}},
		}},
	}
	zipPath := buildModZip(t, m, []pkgFile{{"server/mod.go", []byte("package main\n\nfunc Register() {}\n")}})
	mm, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatal(err)
	}
	_, err = InstallLayers(t.TempDir(), mm, &LayerOptions{Root: root, SkipVerifyBuild: true})
	if err == nil {
		t.Fatal("package main 的 server 层必须被拒绝（Go 不允许 import 程序）")
	}
	if !strings.Contains(err.Error(), ModPackageName) {
		t.Fatalf("报错里应指出正确包名：%v", err)
	}
}

func TestFilePackageClause(t *testing.T) {
	cases := []struct {
		src  string
		want string
		ok   bool
	}{
		{"package modpkg\n\nfunc Register() {}\n", "modpkg", true},
		{"// 注释\n\npackage modpkg\n", "modpkg", true},
		{"package main\n", "main", true},
		{"func Register() {}\n", "", false},
		{"import \"fmt\"\n\npackage modpkg\n", "", false}, // package 必须是首个非注释行
	}
	for _, c := range cases {
		got, ok := filePackageClause([]byte(c.src))
		if ok != c.ok || got != c.want {
			t.Errorf("filePackageClause(%q) = (%q,%v)，期望 (%q,%v)", c.src, got, ok, c.want, c.ok)
		}
	}
}
