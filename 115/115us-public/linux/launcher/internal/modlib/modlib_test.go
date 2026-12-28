package modlib

import (
	"archive/zip"
	"bytes"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"testing"
)

// 本文件的 fixture 全部走**真清单 + 真 size/sha256**：校验一律由引擎的
// modkit.LoadPackage 判，所以用例必须喂它真东西，否则测的是空气。

// manifestJSON 造一份 schema 2、client 层 file.add 的最小合法清单。
func manifestJSON(id, name, author string, requires []string, payload []byte) []byte {
	sum := sha256.Sum256(payload)
	man := map[string]any{
		"schema":      2,
		"id":          id,
		"version":     "1.0.0",
		"name":        name,
		"author":      author,
		"permissions": []string{"client.file.write"},
		"layers": map[string]any{"client": map[string]any{"ops": []any{map[string]any{
			"kind":   "file.add",
			"target": "mods.txt",
			"source": "client/payload.txt",
			"size":   len(payload),
			"sha256": hex.EncodeToString(sum[:]),
		}}}},
	}
	if len(requires) > 0 {
		man["requires"] = requires
	}
	b, err := json.MarshalIndent(man, "", "  ")
	if err != nil {
		panic(err)
	}
	return b
}

// writeModDir 在 root 下落一个真 mod 目录（含清单与 client 层文件）。
func writeModDir(t *testing.T, root, id, name, author string, requires []string, payload []byte) string {
	t.Helper()
	dir := filepath.Join(root, id)
	if err := os.MkdirAll(filepath.Join(dir, "client"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, "client", "payload.txt"), payload, 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, "mod.json"),
		manifestJSON(id, name, author, requires, payload), 0o644); err != nil {
		t.Fatal(err)
	}
	return dir
}

// writeZip 把 name→内容打成 zip（名字里的斜杠就是包内目录）。
func writeZip(t *testing.T, path string, files map[string][]byte) {
	t.Helper()
	names := make([]string, 0, len(files))
	for n := range files {
		names = append(names, n)
	}
	sort.Strings(names)

	var buf bytes.Buffer
	zw := zip.NewWriter(&buf)
	for _, n := range names {
		w, err := zw.Create(n)
		if err != nil {
			t.Fatal(err)
		}
		if _, err := w.Write(files[n]); err != nil {
			t.Fatal(err)
		}
	}
	if err := zw.Close(); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, buf.Bytes(), 0o644); err != nil {
		t.Fatal(err)
	}
}

// zipOfModDir 把一个真实 mod 目录打成 zip：prefix 为空 = 形态 A，非空 = 形态 B 的子目录。
func zipOfModDir(t *testing.T, modDir, prefix string) map[string][]byte {
	t.Helper()
	out := map[string][]byte{}
	err := filepath.WalkDir(modDir, func(p string, d os.DirEntry, err error) error {
		if err != nil || d.IsDir() {
			return err
		}
		rel, err := filepath.Rel(modDir, p)
		if err != nil {
			return err
		}
		b, err := os.ReadFile(p)
		if err != nil {
			return err
		}
		name := filepath.ToSlash(rel)
		if prefix != "" {
			name = strings.TrimSuffix(prefix, "/") + "/" + name
		}
		out[name] = b
		return nil
	})
	if err != nil {
		t.Fatal(err)
	}
	return out
}

func zipNames(t *testing.T, path string) []string {
	t.Helper()
	zr, err := zip.OpenReader(path)
	if err != nil {
		t.Fatal(err)
	}
	defer zr.Close()
	var out []string
	for _, f := range zr.File {
		out = append(out, f.Name)
	}
	sort.Strings(out)
	return out
}

func stagingLeftovers(t *testing.T, dir string) []string {
	t.Helper()
	ents, err := os.ReadDir(dir)
	if err != nil {
		t.Fatal(err)
	}
	var out []string
	for _, e := range ents {
		if strings.HasPrefix(e.Name(), stagingPrefix) {
			out = append(out, e.Name())
		}
	}
	return out
}

// ---------------------------------------------------------------------------

// TestMissingLibraryDirIsEmptyNotAnError：新装的整合包里可能还没有 mods\ 目录 ——
// 读列表要给空表（不是报错、也不该顺手建目录），导入时才按需把它建出来。
func TestMissingLibraryDirIsEmptyNotAnError(t *testing.T) {
	parent := t.TempDir()
	lib := filepath.Join(parent, "mods")
	if _, err := os.Stat(lib); err == nil {
		t.Fatal("前提不成立：库目录不该已经存在")
	}
	s, err := New(lib, "", "")
	if err != nil {
		t.Fatal(err)
	}
	list, _, err := s.List()
	if err != nil {
		t.Fatalf("库目录不存在时读列表不该报错：%v", err)
	}
	if len(list) != 0 {
		t.Fatalf("应当是空表：%+v", list)
	}
	if _, err := os.Stat(lib); err == nil {
		t.Error("读列表不该顺手把库目录建出来（打开页面就写盘）")
	}

	// 导入才建目录
	src := t.TempDir()
	modDir := writeModDir(t, src, "qol.demo", "演示", "作者", nil, []byte("p"))
	zipPath := filepath.Join(t.TempDir(), "demo.zip")
	writeZip(t, zipPath, zipOfModDir(t, modDir, ""))
	if _, err := s.Import(zipPath, false, false); err != nil {
		t.Fatalf("首次导入应当把库目录建出来并落位：%v", err)
	}
	if _, err := os.Stat(filepath.Join(lib, "qol.demo", "mod.json")); err != nil {
		t.Fatalf("落位后应当有 mod.json：%v", err)
	}
}

// TestListFindsModsAtDepthTwoAndReportsFields：认两层、字段齐、不把 mod 内部目录当 mod。
func TestListFindsModsAtDepthTwoAndReportsFields(t *testing.T) {
	lib := t.TempDir()
	s, err := New(lib, "", "")
	if err != nil {
		t.Fatal(err)
	}
	// 一层：<lib>/qol.client-host
	writeModDir(t, lib, "qol.client-host", "客户端DLL框架", "DFO 115us", nil, []byte("host-payload"))
	// 两层：<lib>/examples/hello-verify
	if err := os.MkdirAll(filepath.Join(lib, "examples"), 0o755); err != nil {
		t.Fatal(err)
	}
	writeModDir(t, filepath.Join(lib, "examples"), "hello-verify", "最小样例", "示例作者", nil, []byte("hello"))

	list, _, err := s.List()
	if err != nil {
		t.Fatal(err)
	}
	if len(list) != 2 {
		t.Fatalf("应当认出 2 个 mod（一层 + 两层各一个），实际 %d：%+v", len(list), list)
	}
	byDir := map[string]Mod{}
	for _, m := range list {
		byDir[m.DirName] = m
	}
	one, ok := byDir["qol.client-host"]
	if !ok {
		t.Fatalf("没认出 <lib>/qol.client-host：%+v", byDir)
	}
	if one.ID != "qol.client-host" || one.Name != "客户端DLL框架" || one.Author != "DFO 115us" {
		t.Errorf("字段没读全：%+v", one)
	}
	if len(one.Layers) != 1 || one.Layers[0] != "client" {
		t.Errorf("层应只有 client：%+v", one.Layers)
	}
	if one.AddedAt == "" || one.SizeBytes <= 0 {
		t.Errorf("添加日期/大小没填：%+v", one)
	}
	if one.Installed {
		t.Errorf("没有客户端目录时不该显示「已安装」：%+v", one)
	}
	if len(one.Problems) != 0 {
		t.Errorf("合法 mod 不该有问题：%+v", one.Problems)
	}
	if _, ok := byDir["examples/hello-verify"]; !ok {
		t.Errorf("两层里的 mod 没认出来：%+v", byDir)
	}
	// mod 内部的 client/ 目录不许被当成独立 mod
	if _, bad := byDir["qol.client-host/client"]; bad {
		t.Error("mod 内部目录被当成了独立 mod")
	}
}

// TestListKeepsBrokenModVisibleWithProblems：坏清单也要出现在列表里，并写明原因。
func TestListKeepsBrokenModVisibleWithProblems(t *testing.T) {
	lib := t.TempDir()
	s, _ := New(lib, "", "")
	dir := filepath.Join(lib, "broken")
	if err := os.MkdirAll(filepath.Join(dir, "client"), 0o755); err != nil {
		t.Fatal(err)
	}
	// schema 1 的旧清单：引擎拒绝，但列表要能显示 name。
	old := map[string]any{"schema": 1, "id": "broken", "name": "旧格式", "author": "谁", "version": "0.1"}
	b, _ := json.Marshal(old)
	if err := os.WriteFile(filepath.Join(dir, "mod.json"), b, 0o644); err != nil {
		t.Fatal(err)
	}

	list, _, err := s.List()
	if err != nil {
		t.Fatal(err)
	}
	if len(list) != 1 {
		t.Fatalf("坏清单的 mod 也要出现在列表里，实际 %d 行", len(list))
	}
	if list[0].Name != "旧格式" {
		t.Errorf("宽松解析应当仍能给出名称：%+v", list[0])
	}
	if len(list[0].Problems) == 0 {
		t.Error("旧格式清单必须报出问题（否则玩家会以为它能装）")
	}
}

// TestImportFormA：形态 A = zip 根就是 mod 根，落位目录名取清单 id。
func TestImportFormA(t *testing.T) {
	lib := t.TempDir()
	src := t.TempDir()
	modDir := writeModDir(t, src, "qol.demo", "演示", "作者A", nil, []byte("payload-A"))
	zipPath := filepath.Join(t.TempDir(), "one.zip")
	writeZip(t, zipPath, zipOfModDir(t, modDir, ""))

	s, _ := New(lib, "", "")
	cands, err := s.Inspect(zipPath)
	if err != nil {
		t.Fatal(err)
	}
	if len(cands) != 1 || cands[0].Prefix != "" {
		t.Fatalf("形态 A 应当只有一个空前缀候选：%+v", cands)
	}
	if len(cands[0].Problems) != 0 {
		t.Fatalf("合法包不该有问题：%+v", cands[0].Problems)
	}
	if got := stagingLeftovers(t, lib); len(got) != 0 {
		t.Errorf("Inspect 之后不该留下暂存目录：%v", got)
	}

	rep, err := s.Import(zipPath, false, false)
	if err != nil {
		t.Fatal(err)
	}
	if len(rep.Imported) != 1 || rep.Imported[0] != "qol.demo" {
		t.Fatalf("应当导入到 qol.demo：%+v", rep)
	}
	if _, err := os.Stat(filepath.Join(lib, "qol.demo", "mod.json")); err != nil {
		t.Fatalf("落位后应当有 mod.json：%v", err)
	}
	if _, err := os.Stat(filepath.Join(lib, "qol.demo", "client", "payload.txt")); err != nil {
		t.Fatalf("client 层文件没解出来：%v", err)
	}
	if got := stagingLeftovers(t, lib); len(got) != 0 {
		t.Errorf("导入之后不该留下暂存目录：%v", got)
	}
}

// TestImportFormB：形态 B = zip 里一组 mod 根目录，一次批量导入。
func TestImportFormB(t *testing.T) {
	lib := t.TempDir()
	src := t.TempDir()
	one := writeModDir(t, src, "qol.one", "一号", "作者甲", nil, []byte("p1"))
	two := writeModDir(t, src, "qol.two", "二号", "作者乙", nil, []byte("p2"))

	files := map[string][]byte{}
	for k, v := range zipOfModDir(t, one, "bundle/one-mod") {
		files[k] = v
	}
	for k, v := range zipOfModDir(t, two, "bundle/two-mod") {
		files[k] = v
	}
	zipPath := filepath.Join(t.TempDir(), "many.zip")
	writeZip(t, zipPath, files)

	s, _ := New(lib, "", "")
	rep, err := s.Import(zipPath, false, false)
	if err != nil {
		t.Fatal(err)
	}
	if len(rep.Imported) != 2 {
		t.Fatalf("形态 B 应当一次导入 2 个：%+v", rep)
	}
	sort.Strings(rep.Imported)
	if rep.Imported[0] != "one-mod" || rep.Imported[1] != "two-mod" {
		t.Fatalf("落位目录名应当取 zip 里的子目录名：%+v", rep.Imported)
	}
}

// TestImportRejectsMixedForms：同一个包里混用两种形态 → 拒绝。
func TestImportRejectsMixedForms(t *testing.T) {
	src := t.TempDir()
	modDir := writeModDir(t, src, "qol.demo", "演示", "作者", nil, []byte("x"))
	files := zipOfModDir(t, modDir, "")               // 形态 A
	for k, v := range zipOfModDir(t, modDir, "sub") { // 形态 B
		files["sub/"+k] = v
	}
	zipPath := filepath.Join(t.TempDir(), "mixed.zip")
	writeZip(t, zipPath, files)

	lib := t.TempDir()
	s, _ := New(lib, "", "")
	if _, err := s.Inspect(zipPath); err == nil || !strings.Contains(err.Error(), "只用其中一种") {
		t.Fatalf("混用两种形态必须被拒绝，实际：%v", err)
	}
}

// TestImportKeepsHashMismatchAsWarning：包内文件被改过 ⇒ 与清单 size/sha256 不符。
//
// 业主 2026-10-06「去除 hash 校验」：这**不再**拒绝导入（从前是整批不落盘），
// 而是作为 Candidate.Warnings 如实报出来 —— 界面那条"校验不通过（不能安装）"不能挂它。
func TestImportKeepsHashMismatchAsWarning(t *testing.T) {
	src := t.TempDir()
	good := writeModDir(t, src, "qol.good", "好的", "作者", nil, []byte("p-good"))
	bad := writeModDir(t, src, "qol.bad", "坏的", "作者", nil, []byte("p-bad"))
	// 把 bad 的 client 文件改掉 ⇒ 与清单里的 size/sha256 不符。
	if err := os.WriteFile(filepath.Join(bad, "client", "payload.txt"), []byte("tampered"), 0o644); err != nil {
		t.Fatal(err)
	}
	files := map[string][]byte{}
	for k, v := range zipOfModDir(t, good, "mods/good") {
		files[k] = v
	}
	for k, v := range zipOfModDir(t, bad, "mods/bad") {
		files[k] = v
	}
	zipPath := filepath.Join(t.TempDir(), "bad.zip")
	writeZip(t, zipPath, files)

	lib := t.TempDir()
	s, _ := New(lib, "", "")
	rep, err := s.Import(zipPath, false, false)
	if err != nil {
		t.Fatalf("哈希不符不该再拒绝导入：%v", err)
	}
	if len(rep.Imported) != 2 {
		t.Fatalf("两份都该落位，实际 %+v", rep.Imported)
	}
	// 提示必须挂在"坏"的那一份上，且**不能**出现在 Problems 里（那会让它变成"不能安装"）。
	for _, c := range rep.Candidates {
		switch c.DirName {
		case "bad":
			if len(c.Problems) != 0 {
				t.Errorf("哈希不符不该算问题（Problems）：%+v", c.Problems)
			}
			if len(c.Warnings) == 0 {
				t.Error("哈希不符必须留提示（Warnings）")
			}
		case "good":
			if len(c.Warnings) != 0 || len(c.Problems) != 0 {
				t.Errorf("没被改过的那份不该有任何提示：problems=%v warnings=%v", c.Problems, c.Warnings)
			}
		}
	}
	for _, name := range []string{"good", "bad"} {
		if _, statErr := os.Stat(filepath.Join(lib, name)); statErr != nil {
			t.Errorf("哈希不符不再阻断，%s 应当落位：%v", name, statErr)
		}
	}
}

// TestImportSkipsExistingUnlessOverwrite：目标已存在默认跳过，勾了覆盖才替换。
func TestImportSkipsExistingUnlessOverwrite(t *testing.T) {
	lib := t.TempDir()
	src := t.TempDir()
	modDir := writeModDir(t, src, "qol.demo", "演示", "作者", nil, []byte("v1"))
	zipPath := filepath.Join(t.TempDir(), "demo.zip")
	writeZip(t, zipPath, zipOfModDir(t, modDir, ""))

	s, _ := New(lib, "", "")
	if _, err := s.Import(zipPath, false, false); err != nil {
		t.Fatal(err)
	}
	rep, err := s.Import(zipPath, false, false)
	if err != nil {
		t.Fatal(err)
	}
	if len(rep.Skipped) != 1 || len(rep.Imported) != 0 {
		t.Fatalf("已存在且未选覆盖 → 应当跳过：%+v", rep)
	}
	// 覆盖：把库里的文件改脏，导入后应当回到包里的内容。
	if err := os.WriteFile(filepath.Join(lib, "qol.demo", "client", "payload.txt"), []byte("dirty"), 0o644); err != nil {
		t.Fatal(err)
	}
	rep, err = s.Import(zipPath, true, false)
	if err != nil {
		t.Fatal(err)
	}
	if len(rep.Imported) != 1 {
		t.Fatalf("勾了覆盖就该真的替换：%+v", rep)
	}
	got, _ := os.ReadFile(filepath.Join(lib, "qol.demo", "client", "payload.txt"))
	if string(got) != "v1" {
		t.Errorf("覆盖之后内容应当来自包：%q", got)
	}
}

// TestExportSingleIsFormAAndMultiIsFormB：导出形态与导入形态自洽（往返）。
func TestExportSingleIsFormAAndMultiIsFormB(t *testing.T) {
	lib := t.TempDir()
	s, _ := New(lib, "", "")
	writeModDir(t, lib, "qol.one", "一号", "作者甲", nil, []byte("p1"))
	writeModDir(t, lib, "qol.two", "二号", "作者乙", nil, []byte("p2"))

	// 单个 → 形态 A：包根就是 mod 根
	var single bytes.Buffer
	if _, err := s.Export([]string{"qol.one"}, &single); err != nil {
		t.Fatal(err)
	}
	singlePath := filepath.Join(t.TempDir(), "single.zip")
	if err := os.WriteFile(singlePath, single.Bytes(), 0o644); err != nil {
		t.Fatal(err)
	}
	for _, want := range []string{"mod.json", "client/payload.txt"} {
		if !contains(zipNames(t, singlePath), want) {
			t.Errorf("形态 A 的包里应当有 %q：%v", want, zipNames(t, singlePath))
		}
	}

	// 多个 → 形态 B：每个 mod 一个子目录
	var multi bytes.Buffer
	if _, err := s.Export([]string{"qol.one", "qol.two"}, &multi); err != nil {
		t.Fatal(err)
	}
	multiPath := filepath.Join(t.TempDir(), "multi.zip")
	if err := os.WriteFile(multiPath, multi.Bytes(), 0o644); err != nil {
		t.Fatal(err)
	}
	for _, want := range []string{"qol.one/mod.json", "qol.two/mod.json"} {
		if !contains(zipNames(t, multiPath), want) {
			t.Errorf("形态 B 的包里应当有 %q：%v", want, zipNames(t, multiPath))
		}
	}

	// 往返：两种产物都能被重新导入（换个空库）。
	for _, src := range []string{singlePath, multiPath} {
		lib2 := t.TempDir()
		s2, _ := New(lib2, "", "")
		rep, err := s2.Import(src, false, false)
		if err != nil {
			t.Fatalf("导出的包必须能被重新导入（%s）：%v", filepath.Base(src), err)
		}
		if len(rep.Imported) == 0 {
			t.Fatalf("往返导入没有落位任何 mod（%s）", filepath.Base(src))
		}
	}
}

// TestDeleteRefusesWhileRequired：被依赖的 mod 不许删；删掉依赖方之后就放行。
func TestDeleteRefusesWhileRequired(t *testing.T) {
	lib := t.TempDir()
	s, _ := New(lib, "", "")
	writeModDir(t, lib, "base.mod", "底座", "作者", nil, []byte("base"))
	writeModDir(t, lib, "plugin.mod", "插件", "作者", []string{"base.mod"}, []byte("plugin"))

	if _, err := s.Delete([]string{"base.mod"}); err == nil {
		t.Fatal("被 plugin.mod 依赖时不许删 base.mod")
	}
	if _, err := os.Stat(filepath.Join(lib, "base.mod")); err != nil {
		t.Fatalf("拒绝之后现场必须原样：%v", err)
	}
	res, err := s.Delete([]string{"plugin.mod"})
	if err != nil || len(res.Done) != 1 {
		t.Fatalf("删依赖方应当成功：%+v %v", res, err)
	}
	if _, err := s.Delete([]string{"base.mod"}); err != nil {
		t.Fatalf("依赖方已走，底座应当可删：%v", err)
	}
}

// TestResolveAndPickRejectEscape：界面传来的键不许拼出库外路径。
func TestResolveAndPickRejectEscape(t *testing.T) {
	lib := t.TempDir()
	s, _ := New(lib, "", "")
	for _, bad := range []string{"", "../outside", "..\\outside", "C:/windows", "/abs"} {
		if _, err := s.Resolve(bad); err == nil {
			t.Errorf("Resolve(%q) 应当被拒绝", bad)
		}
	}
	if _, err := s.Export([]string{"../escape"}, io.Discard); err == nil {
		t.Error("导出不许接受越界的键")
	}
	if _, err := s.Delete([]string{"../escape"}); err == nil {
		t.Error("删除不许接受越界的键")
	}
}

// TestImportRejectsManifestIDSideEffects：清单 id 里的上跳不能把文件写到库外面。
func TestImportRejectsManifestIDSideEffects(t *testing.T) {
	lib := t.TempDir()
	payload := []byte("evil")
	sum := sha256.Sum256(payload)
	man := fmt.Sprintf(`{"schema":2,"id":"../evil","version":"1","name":"evil",`+
		`"permissions":["client.file.write"],"layers":{"client":{"ops":[`+
		`{"kind":"file.add","target":"a.txt","source":"client/payload.txt","size":%d,"sha256":"%s"}]}}}`,
		len(payload), hex.EncodeToString(sum[:]))
	files := map[string][]byte{
		"mod.json":           []byte(man),
		"client/payload.txt": payload,
	}
	zipPath := filepath.Join(t.TempDir(), "evil.zip")
	writeZip(t, zipPath, files)

	s, _ := New(lib, "", "")
	rep, err := s.Import(zipPath, false, false)
	if err == nil {
		t.Fatalf("清单 id 含上跳必须被拒绝：%+v", rep)
	}
	if _, statErr := os.Stat(filepath.Join(filepath.Dir(lib), "evil")); statErr == nil {
		t.Fatal("文件被写到库外面去了（zip-slip）")
	}
	if got := stagingLeftovers(t, lib); len(got) != 0 {
		t.Errorf("暂存目录没清干净：%v", got)
	}
}

func contains(list []string, want string) bool {
	for _, s := range list {
		if s == want {
			return true
		}
	}
	return false
}
