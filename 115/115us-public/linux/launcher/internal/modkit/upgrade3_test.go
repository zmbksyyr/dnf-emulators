package modkit

import (
	"archive/zip"
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// 本文件钉住"升级判定"的**粒度**（2026-10-06 业主定调）。
//
// 上一轮的判定是"同 id + 清单指纹不同 ⇒ 升级"，太粗：清单里只改了描述、行尾或版本
// 这类不落盘的东西，包内容一字没变，也会被判成升级 → 白白多做一次"按备份还原 + 重放"。
// 业主的 qol.client-host 就是这个情形（实测：注册表里存的是 dist 那个 zip 的指纹
// de60714e/5f967c04，现在这个包是目录形态、mod.json 8be98427，而两者声明的落盘内容
// 完全一样：file.add ChineseLocalization.dll sha256=d674c078…，现场也是 d674c078…）。
//
// 现在的判定：**同 id ∧ 清单指纹变了 ∧ 包内容也变了** 才算升级。
// "包内容"用内容指纹比对——把清单声明的内容动作与注册表里登记的"当初装进去的那一份"
// 逐条对齐（见 layerplan.go 的 packageChanged / contentUnchanged）。
//
// 为什么不能只比注册表里的 packageSHA256：它是**容器**指纹（zip 文件哈希；目录形态按
// OpenPackage 的定义就是 mod.json 的哈希）。同一个 mod.json 装成 zip 与目录、或只是
// 重新打一次包，容器哈希都会变，而落盘内容一字不差——正是下面第一条用例要拦住的假升级。

// ---------------------------------------------------------------------------
// 夹具：可控行尾的清单字节 + 目录形态包
// ---------------------------------------------------------------------------

// manifestBytesWithEOL 把清单 map 序列化成字节，并按需把 LF 换成 CRLF。
// 这样能造出"清单指纹不同、内容声明完全相同"的两份包。
func manifestBytesWithEOL(t *testing.T, m map[string]any, crlf bool) []byte {
	t.Helper()
	raw, err := json.MarshalIndent(m, "", "  ")
	if err != nil {
		t.Fatal(err)
	}
	if crlf {
		raw = bytes.ReplaceAll(raw, []byte("\n"), []byte("\r\n"))
	}
	return raw
}

// buildModDir 造一个**目录形态**的包（mod.json 给原始字节，便于精确控制字节差异）。
func buildModDir(t *testing.T, manifest []byte, files []pkgFile) string {
	t.Helper()
	dir := t.TempDir()
	if err := os.WriteFile(filepath.Join(dir, ManifestFile), manifest, 0o644); err != nil {
		t.Fatal(err)
	}
	for _, pf := range files {
		full := filepath.Join(dir, filepath.FromSlash(pf.name))
		if err := os.MkdirAll(filepath.Dir(full), 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(full, pf.data, 0o644); err != nil {
			t.Fatal(err)
		}
	}
	return dir
}

// buildModZipBytes 打一个 zip，mod.json 用给定字节。
// （buildModZip 只收 map，控不了行尾——而"只差字节"正是本文件要复现的现场。）
func buildModZipBytes(t *testing.T, manifest []byte, files []pkgFile) string {
	t.Helper()
	p := filepath.Join(t.TempDir(), "mod.zip")
	f, err := os.Create(p)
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
	write(ManifestFile, manifest)
	for _, pf := range files {
		write(pf.name, pf.data)
	}
	if err := zw.Close(); err != nil {
		t.Fatal(err)
	}
	if err := f.Close(); err != nil {
		t.Fatal(err)
	}
	return p
}

func mustLoadPackage(t *testing.T, path string, allowDir bool) *Manifest2 {
	t.Helper()
	m, err := LoadPackage(path, allowDir)
	if err != nil {
		t.Fatalf("装载包 %s 失败：%v", path, err)
	}
	return m
}

func mustRegistry(t *testing.T, client string) *Registry {
	t.Helper()
	reg, err := LoadRegistry(client)
	if err != nil {
		t.Fatal(err)
	}
	return reg
}

func mustPlan(t *testing.T, m *Manifest2, client string) *LayerPlan {
	t.Helper()
	p, err := BuildLayerPlanWithRoot(m, client, mustRegistry(t, client), "")
	if err != nil {
		t.Fatal(err)
	}
	return p
}

func findStep(plan *LayerPlan, kind, target string) *LayerStep {
	for i := range plan.Steps {
		if plan.Steps[i].Kind == kind && plan.Steps[i].Target == target {
			return &plan.Steps[i]
		}
	}
	return nil
}

func joinedLines(in []string) string { return strings.Join(in, "\n") }

// ---------------------------------------------------------------------------
// ① 只差清单字节 ⇒ 不是升级：判"已就绪"，且一个字节都不写
// ---------------------------------------------------------------------------

// TestManifestOnlyDifferenceIsNotUpgrade 是本次收细的主用例。
//
// 包内容完全一样，只有 mod.json 的字节不同（LF vs CRLF）；两种包形态都要判"不是升级"：
//   - 目录形态：包指纹按定义等于清单指纹，比它没有信息量（业主的真实形态）；
//   - zip 形态：容器哈希必然跟着 mod.json 的字节变，比它同样得不出"内容变了"（假升级）。
func TestManifestOnlyDifferenceIsNotUpgrade(t *testing.T) {
	payload := []byte("client-host payload\n")
	target := "qol/dll.bin"
	lf := manifestBytesWithEOL(t, upgradeManifest("qol.same", "1.0.0", target, payload), false)
	crlf := manifestBytesWithEOL(t, upgradeManifest("qol.same", "1.0.0", target, payload), true)
	if bytes.Equal(lf, crlf) {
		t.Fatal("夹具没造出清单字节差异")
	}

	for _, form := range []string{"dir", "zip"} {
		t.Run(form, func(t *testing.T) {
			client := t.TempDir()
			files := []pkgFile{{"client/payload.bin", payload}}
			var first, second string
			if form == "dir" {
				first, second = buildModDir(t, lf, files), buildModDir(t, crlf, files)
			} else {
				first, second = buildModZipBytes(t, lf, files), buildModZipBytes(t, crlf, files)
			}
			allowDir := form == "dir"

			// 先按第一份装好。
			if _, err := InstallLayers(client, mustLoadPackage(t, first, allowDir), &LayerOptions{}); err != nil {
				t.Fatalf("前置安装失败：%v", err)
			}
			installed := filepath.Join(client, filepath.FromSlash(target))
			before, err := os.Stat(installed)
			if err != nil {
				t.Fatal(err)
			}

			// 再用"只差清单字节"的第二份装一次。
			m2 := mustLoadPackage(t, second, allowDir)

			// 先证明这条用例确实落在"假升级"的判定面上：清单指纹不同，而且**容器口径**的
			// 包指纹也不同（目录形态下包指纹就是清单指纹；zip 形态下换行改了整包哈希就变）。
			// 也就是说：只比清单指纹、或"清单指纹 + 包指纹"都必然判升级——必须靠内容指纹才判得对。
			recBefore := mustRegistry(t, client).find("qol.same")
			if recBefore == nil {
				t.Fatal("注册表里没有记录")
			}
			if strings.EqualFold(recBefore.ManifestSHA256, m2.manifestSHA()) {
				t.Fatal("夹具没造出清单指纹差异，测不到本次收细的粒度")
			}
			if strings.EqualFold(recBefore.PackageSHA256, m2.PackageSHA()) {
				t.Fatal("夹具没造出包指纹差异，测不到本次收细的粒度")
			}

			plan := mustPlan(t, m2, client)

			if plan.UpgradeFrom != "" {
				t.Fatalf("只差清单字节不该判成升级（UpgradeFrom=%q）", plan.UpgradeFrom)
			}
			if plan.Blocked() {
				t.Fatalf("不该被阻断：%s", joinedLines(plan.Conflicts))
			}
			step := findStep(plan, KindFileAdd, target)
			if step == nil {
				t.Fatalf("计划里找不到 file.add %s：%+v", target, plan.Steps)
			}
			if step.Status != StepSkip {
				t.Fatalf("目标内容一致就该判「已就绪」，实际 %s（%s）", step.Status, step.Reason)
			}
			if strings.Contains(step.Reason, "内容不同") {
				t.Fatalf("不该报「目标已存在且内容不同」：%s", step.Reason)
			}
			if !strings.Contains(joinedLines(plan.Format()), "不按升级处理") {
				t.Fatalf("计划里没说明为什么不算升级：\n%s", joinedLines(plan.Format()))
			}

			res, err := InstallLayers(client, m2, &LayerOptions{})
			if err != nil {
				t.Fatalf("安装失败：%v", err)
			}
			if res.Applied != 0 {
				t.Fatalf("没有内容要写，不该有执行步骤：applied=%d\n%s", res.Applied, joinedLines(res.Lines))
			}
			if strings.Contains(joinedLines(res.Lines), "已还原旧条目") {
				t.Fatalf("不该做还原：\n%s", joinedLines(res.Lines))
			}
			got, err := os.ReadFile(installed)
			if err != nil || !bytes.Equal(got, payload) {
				t.Fatalf("文件被动过：%q err=%v", got, err)
			}
			after, err := os.Stat(installed)
			if err != nil {
				t.Fatal(err)
			}
			if !after.ModTime().Equal(before.ModTime()) {
				t.Fatalf("没有内容要写，不该重写文件（mtime %v → %v）", before.ModTime(), after.ModTime())
			}

			// 记录里的清单指纹要刷新到这一份：否则每次打开页面都会重复提示"清单变了"。
			rec := mustRegistry(t, client).find("qol.same")
			if rec == nil {
				t.Fatal("注册表里没有记录")
			}
			if !strings.EqualFold(rec.ManifestSHA256, shaHex(crlf)) {
				t.Fatalf("注册表的清单指纹没刷新：%s", short(rec.ManifestSHA256))
			}
		})
	}
}

// ---------------------------------------------------------------------------
// ② 清单与包内容都变了 ⇒ 仍判升级：先按备份还原，再重放
// ---------------------------------------------------------------------------

// TestManifestAndContentChangeIsUpgrade 钉住"真升级一步都不能少"。
// 用**目录形态**（业主的形态）走一遍：容器指纹在这条路上没有信息量，
// 判定完全落在内容指纹上——内容变了就必须还原 + 重放，不能因为包指纹不可用就放过。
func TestManifestAndContentChangeIsUpgrade(t *testing.T) {
	client := t.TempDir()
	target := "up.dir/a.txt"
	v1 := []byte("version-one\n")
	v2 := []byte("version-two\n")

	dir1 := buildModDir(t, manifestBytesWithEOL(t, upgradeManifest("up.dir", "1.0.0", target, v1), false),
		[]pkgFile{{"client/payload.bin", v1}})
	if _, err := InstallLayers(client, mustLoadPackage(t, dir1, true), &LayerOptions{}); err != nil {
		t.Fatalf("v1 安装失败：%v", err)
	}

	dir2 := buildModDir(t, manifestBytesWithEOL(t, upgradeManifest("up.dir", "2.0.0", target, v2), false),
		[]pkgFile{{"client/payload.bin", v2}})
	m2 := mustLoadPackage(t, dir2, true)

	plan := mustPlan(t, m2, client)
	if plan.Blocked() {
		t.Fatalf("真升级不该被阻断：%s", joinedLines(plan.Conflicts))
	}
	if plan.UpgradeFrom != "1.0.0" {
		t.Fatalf("内容变了却没判成升级（UpgradeFrom=%q）", plan.UpgradeFrom)
	}
	if !strings.Contains(joinedLines(plan.Format()), "按**升级**处理") {
		t.Fatalf("计划输出里没有升级说明：\n%s", joinedLines(plan.Format()))
	}
	if step := findStep(plan, KindFileAdd, target); step == nil || step.Status != StepApply {
		t.Fatalf("升级接管旧落位时该判 apply：%+v", step)
	}

	res, err := InstallLayers(client, m2, &LayerOptions{})
	if err != nil {
		t.Fatalf("升级安装失败：%v", err)
	}
	if !strings.Contains(joinedLines(res.Lines), "已还原旧条目") {
		t.Fatalf("升级没有先还原旧条目：\n%s", joinedLines(res.Lines))
	}
	got, err := os.ReadFile(filepath.Join(client, filepath.FromSlash(target)))
	if err != nil || !bytes.Equal(got, v2) {
		t.Fatalf("升级后内容不对：%q err=%v", got, err)
	}

	// 卸载仍要按最终凭据还原到"原本不存在"。
	if _, err := UninstallLayers(client, "up.dir", &UninstallOptions{}); err != nil {
		t.Fatalf("升级后卸载失败：%v", err)
	}
	if _, err := os.Stat(filepath.Join(client, filepath.FromSlash(target))); !os.IsNotExist(err) {
		t.Fatal("卸载后文件仍在")
	}
}

// ---------------------------------------------------------------------------
// ③ 只差清单字节时，安全边界一条都不能松
// ---------------------------------------------------------------------------

// TestManifestOnlyChangeStillRefusesThirdPartyChange 钉住"轻判不等于放水"：
// 清单只差字节、目标内容却是别人改过的，仍然必须阻断并保留现场——
// 不能因为"这次不算升级"就顺手把它当"已就绪"覆盖掉。
func TestManifestOnlyChangeStillRefusesThirdPartyChange(t *testing.T) {
	client := t.TempDir()
	target := "qol/third.txt"
	ours := []byte("ours\n")
	lf := manifestBytesWithEOL(t, upgradeManifest("qol.third", "1.0.0", target, ours), false)
	crlf := manifestBytesWithEOL(t, upgradeManifest("qol.third", "1.0.0", target, ours), true)

	dir1 := buildModDir(t, lf, []pkgFile{{"client/payload.bin", ours}})
	if _, err := InstallLayers(client, mustLoadPackage(t, dir1, true), &LayerOptions{}); err != nil {
		t.Fatalf("前置安装失败：%v", err)
	}
	full := filepath.Join(client, filepath.FromSlash(target))
	if err := os.WriteFile(full, []byte("third party\n"), 0o644); err != nil {
		t.Fatal(err)
	}

	dir2 := buildModDir(t, crlf, []pkgFile{{"client/payload.bin", ours}})
	m2 := mustLoadPackage(t, dir2, true)
	plan := mustPlan(t, m2, client)
	if plan.UpgradeFrom != "" {
		t.Fatalf("只差清单字节不该判成升级（UpgradeFrom=%q）", plan.UpgradeFrom)
	}
	if !plan.Blocked() {
		t.Fatal("现场被第三方改过时应当阻断")
	}
	if step := findStep(plan, KindFileAdd, target); step == nil || step.Status != StepBlocked ||
		!strings.Contains(step.Reason, "内容不同") {
		t.Fatalf("该按「目标已存在且内容不同」阻断：%+v", step)
	}
	if _, err := InstallLayers(client, m2, &LayerOptions{}); err == nil {
		t.Fatal("现场被第三方改过时应当拒绝安装")
	}
	got, _ := os.ReadFile(full)
	if string(got) != "third party\n" {
		t.Fatalf("第三方改动被抹掉了：%q", got)
	}
}

// ---------------------------------------------------------------------------
// ④ 内容没法比对的动作仍然保守地判升级
// ---------------------------------------------------------------------------

// TestUnprovableContentStaysUpgrade 钉住收细的**边界**：exe.patch 的"补丁后整文件哈希"
// 不在清单里，注册表也没有可比对的内容哈希，于是即便清单只差字节，引擎也只能保守地
// 按升级走（先按备份还原原始 EXE、再重打补丁）。方向安全：宁可白做一次，也不漏动作。
func TestUnprovableContentStaysUpgrade(t *testing.T) {
	client := t.TempDir()
	pristine := bytes.Repeat([]byte{0xAA}, 64)
	if err := os.WriteFile(filepath.Join(client, "DFO.exe"), pristine, 0o644); err != nil {
		t.Fatal(err)
	}
	exe := func(version string) map[string]any {
		return map[string]any{
			"schema": Schema2, "id": "exe.same", "version": version, "name": "n",
			"permissions": []string{PermExePatch},
			"layers": map[string]any{"client": map[string]any{"ops": []map[string]any{{
				"kind": KindExePatch, "target": "DFO.exe",
				"sourceSHA256": shaHex(pristine),
				"patches":      []map[string]any{{"offset": 0, "before": "aa", "after": "bb"}},
			}}}},
		}
	}
	dir1 := buildModDir(t, manifestBytesWithEOL(t, exe("1.0.0"), false),
		[]pkgFile{{"client/note.txt", []byte("声明了 client 层就得有 client/ 目录\n")}})
	if _, err := InstallLayers(client, mustLoadPackage(t, dir1, true), &LayerOptions{}); err != nil {
		t.Fatalf("v1 补丁安装失败：%v", err)
	}
	dir2 := buildModDir(t, manifestBytesWithEOL(t, exe("1.0.0"), true),
		[]pkgFile{{"client/note.txt", []byte("声明了 client 层就得有 client/ 目录\n")}})
	plan := mustPlan(t, mustLoadPackage(t, dir2, true), client)
	if plan.UpgradeFrom != "1.0.0" {
		t.Fatalf("内容不可比对时该保守判升级（UpgradeFrom=%q）", plan.UpgradeFrom)
	}
	if plan.Blocked() {
		t.Fatalf("exe.patch 升级不该被阻断：%s", joinedLines(plan.Conflicts))
	}
	if _, err := InstallLayers(client, mustLoadPackage(t, dir2, true), &LayerOptions{}); err != nil {
		t.Fatalf("升级安装失败：%v", err)
	}
	got, _ := os.ReadFile(filepath.Join(client, "DFO.exe"))
	if got[0] != 0xBB {
		t.Fatalf("补丁没生效：%x", got[0])
	}
}
