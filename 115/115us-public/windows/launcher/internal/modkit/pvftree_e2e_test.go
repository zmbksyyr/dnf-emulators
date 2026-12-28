package modkit

// pvftree_e2e_test.go —— **接线后**的端到端验收：清单声明 pvf.tree + 包内 pvf/ 目录，
// 走完整的 计划 → 装载 → 卸载 链路。跑在真客户端三件套的临时副本上。
//
//	PVF_INSTALL_SRC_CLIENT=C:\Game\dof\115us\DFO
//	PVF_INSTALL_SRC_INNER=C:\Game\dof\115us\115\server\work\client-build\Script.inner.pvf

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// TestPVFTreeUpgradeThenUninstall：**升级路径**（v1 装 → v2 同 id 升级 → 卸载）。
//
// 这条专门钉住一个实测撞到的 bug：升级是"先按旧备份还原旧条目、再按新清单重放"，
// 而**还原不会删掉备份文件**（只有卸载才整目录删）。所以 v2 装载时
// `backups/<id>/Script.pvf` 必然已存在 —— 若那里写成"已存在就拒绝"，片段树 mod
// 就**根本没法升级**。判据同时要求 v1 织入的条目在升级后**必须消失**（旧版本要退场）。
func TestPVFTreeUpgradeThenUninstall(t *testing.T) {
	srcClient := os.Getenv("PVF_INSTALL_SRC_CLIENT")
	srcInner := os.Getenv("PVF_INSTALL_SRC_INNER")
	if srcClient == "" || srcInner == "" {
		t.Skip("未设 PVF_INSTALL_SRC_CLIENT / PVF_INSTALL_SRC_INNER")
	}
	base := t.TempDir()
	client := filepath.Join(base, "client")
	root := filepath.Join(base, "root")
	if err := os.MkdirAll(client, 0o755); err != nil {
		t.Fatal(err)
	}
	t.Log("复制真客户端三件套 + 内层归档到临时目录（约 1.7 GB）…")
	copyForTest(t, filepath.Join(srcClient, "DFO.exe"), filepath.Join(client, "DFO.exe"))
	copyForTest(t, filepath.Join(srcClient, "sk.dat"), filepath.Join(client, "sk.dat"))
	copyForTest(t, filepath.Join(srcClient, "Script.pvf"), filepath.Join(client, "Script.pvf"))
	innerDir := filepath.Join(root, "server", "work", "client-build")
	if err := os.MkdirAll(innerDir, 0o755); err != nil {
		t.Fatal(err)
	}
	copyForTest(t, srcInner, filepath.Join(innerDir, "Script.inner.pvf"))

	outer := filepath.Join(client, "Script.pvf")
	origSHA, origSize, err := fileSHA256Of(outer)
	if err != nil {
		t.Fatal(err)
	}
	mkPkg := func(version, fragName string, cells []byte) *Manifest2 {
		manifest := map[string]any{
			"schema": 2, "id": "demo.pvf-tree", "version": version, "name": "片段树升级样例",
			"permissions": []string{"pvf.merge"},
			"layers": map[string]any{
				"pvf": map[string]any{"ops": []map[string]any{{"kind": "tree"}}},
			},
		}
		zipPath := buildModZip(t, manifest, []pkgFile{{"pvf/" + fragName, cells}})
		m, err := LoadPackage(zipPath, false)
		if err != nil {
			t.Fatalf("LoadPackage %s: %v", version, err)
		}
		return m
	}
	v1 := mkPkg("1.0.0", "pvfmod/selfcheck/v1.txt", mkCells(t, 10, 0x11))
	v2 := mkPkg("2.0.0", "pvfmod/selfcheck/v2.txt", mkCells(t, 15, 0x22))

	if _, err := InstallLayers(client, v1, &LayerOptions{Root: root}); err != nil {
		t.Fatalf("装 v1: %v", err)
	}
	v1SHA, _, _ := fileSHA256Of(outer)
	if v1SHA == origSHA {
		t.Fatal("装 v1 后外层没变")
	}
	t.Logf("v1 装好：外层 %s", v1SHA[:12])

	// 升级到 v2：这一步从前会因"备份已存在"被整次拒绝
	if _, err := InstallLayers(client, v2, &LayerOptions{Root: root}); err != nil {
		t.Fatalf("升级到 v2 失败（旧备份没被清/覆盖？）：%v", err)
	}
	v2SHA, _, _ := fileSHA256Of(outer)
	if v2SHA == v1SHA || v2SHA == origSHA {
		t.Fatalf("升级后外层应是第三种状态：orig=%s v1=%s v2=%s", origSHA[:12], v1SHA[:12], v2SHA[:12])
	}
	t.Logf("升级到 v2 成功：外层 %s", v2SHA[:12])

	// 旧版本要退场：v1 织入的条目必须消失，v2 的必须在
	check := filepath.Join(base, "check.inner.pvf")
	if _, err := UnwrapClientPVF(client, outer, check); err != nil {
		t.Fatalf("剥壳失败：%v", err)
	}
	if _, ok := pvfReadEntryAt(t, check, "pvfmod/selfcheck/v1.txt"); ok {
		t.Fatal("升级后 v1 织入的条目还在（旧版本没退场）")
	}
	if _, ok := pvfReadEntryAt(t, check, "pvfmod/selfcheck/v2.txt"); !ok {
		t.Fatal("升级后 v2 织入的条目不在")
	}
	os.Remove(check)
	t.Log("升级判据通过：v1 条目已退场、v2 条目已在 ✅")

	if _, err := UninstallLayers(client, "demo.pvf-tree", &UninstallOptions{}); err != nil {
		t.Fatalf("卸载: %v", err)
	}
	backSHA, backSize, _ := fileSHA256Of(outer)
	if backSHA != origSHA || backSize != origSize {
		t.Fatalf("卸载后没回到原样：%s/%d ≠ %s/%d", backSHA[:12], backSize, origSHA[:12], origSize)
	}
	t.Logf("** 升级后卸载仍逐字节回到原样（%d 字节 / %s）✅ **", backSize, backSHA[:12])
}

func TestPVFTreeEndToEndThroughManifest(t *testing.T) {
	srcClient := os.Getenv("PVF_INSTALL_SRC_CLIENT")
	srcInner := os.Getenv("PVF_INSTALL_SRC_INNER")
	if srcClient == "" || srcInner == "" {
		t.Skip("未设 PVF_INSTALL_SRC_CLIENT / PVF_INSTALL_SRC_INNER")
	}
	base := t.TempDir()
	client := filepath.Join(base, "client")
	root := filepath.Join(base, "root")
	if err := os.MkdirAll(client, 0o755); err != nil {
		t.Fatal(err)
	}
	t.Log("复制真客户端三件套 + 内层归档到临时目录（约 1.7 GB）…")
	copyForTest(t, filepath.Join(srcClient, "DFO.exe"), filepath.Join(client, "DFO.exe"))
	copyForTest(t, filepath.Join(srcClient, "sk.dat"), filepath.Join(client, "sk.dat"))
	copyForTest(t, filepath.Join(srcClient, "Script.pvf"), filepath.Join(client, "Script.pvf"))
	innerDir := filepath.Join(root, "server", "work", "client-build")
	if err := os.MkdirAll(innerDir, 0o755); err != nil {
		t.Fatal(err)
	}
	copyForTest(t, srcInner, filepath.Join(innerDir, "Script.inner.pvf"))

	outer := filepath.Join(client, "Script.pvf")
	origSHA, origSize, err := fileSHA256Of(outer)
	if err != nil {
		t.Fatal(err)
	}

	// 合成 mod 包：pvf 层只声明一条 tree 动作；内容全在 pvf/ 目录里。
	cover := mkCells(t, 10, 0x66)
	woven := mkCells(t, 15, 0x99)
	manifest := map[string]any{
		"schema": 2, "id": "demo.pvf-tree", "version": "1.0.0", "name": "片段树样例",
		// 只声明 pvf.merge —— tree 不执行任何脚本，不该被迫声明 exec.script。
		"permissions": []string{"pvf.merge"},
		"layers": map[string]any{
			"pvf": map[string]any{"ops": []map[string]any{{"kind": "tree", "note": "端到端样例"}}},
		},
	}
	files := []pkgFile{
		{"pvf/equipment/character/archer/avatar/belt/117530000.equ", cover},
		{"pvf/pvfmod/selfcheck/e2e.txt", woven},
	}
	zipPath := buildModZip(t, manifest, files)

	m, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatalf("LoadPackage: %v", err)
	}
	reg, err := LoadRegistry(client)
	if err != nil {
		t.Fatal(err)
	}

	// ---- 计划：必须逐片段列出覆盖 / 织入 ----
	plan, err := BuildLayerPlanWithRoot(m, client, reg, root)
	if err != nil {
		t.Fatalf("BuildLayerPlanWithRoot: %v", err)
	}
	var coverSteps, weaveSteps int
	for _, s := range plan.Steps {
		t.Logf("  计划 [%s] %s %s  %s", s.Status, s.Kind, s.Target, s.Note)
		switch s.Kind {
		case "pvf.覆盖":
			coverSteps++
		case "pvf.织入":
			weaveSteps++
		default:
			if strings.HasPrefix(s.Kind, "pvf.") && s.Status == StepBlocked {
				t.Fatalf("计划出现阻断行：%s %s", s.Kind, s.Reason)
			}
		}
	}
	if coverSteps != 1 || weaveSteps != 1 {
		t.Fatalf("计划应列出 覆盖 1 / 织入 1，实为 %d / %d", coverSteps, weaveSteps)
	}

	// ---- 装载 ----
	if _, err := InstallLayers(client, m, &LayerOptions{Root: root}); err != nil {
		t.Fatalf("InstallLayers: %v", err)
	}
	instSHA, instSize, err := fileSHA256Of(outer)
	if err != nil {
		t.Fatal(err)
	}
	if instSHA == origSHA {
		t.Fatal("装载后外层没变")
	}
	t.Logf("装载：外层 %d → %d 字节（%s → %s）", origSize, instSize, origSHA[:12], instSHA[:12])

	// 验：剥壳装完的外层，两条片段都要在
	check := filepath.Join(base, "check.inner.pvf")
	if _, err := UnwrapClientPVF(client, outer, check); err != nil {
		t.Fatalf("剥壳失败：%v", err)
	}
	if got, ok := pvfReadEntryAt(t, check, "equipment/character/archer/avatar/belt/117530000.equ"); !ok || string(got) != string(cover) {
		t.Fatalf("覆盖没落位（ok=%v）", ok)
	}
	if got, ok := pvfReadEntryAt(t, check, "pvfmod/selfcheck/e2e.txt"); !ok || string(got) != string(woven) {
		t.Fatalf("织入没落位（ok=%v）", ok)
	}
	os.Remove(check)
	t.Log("装载判据通过：覆盖与织入都读得回来 ✅")

	// ---- 卸载：外层必须逐字节回到原样 ----
	if _, err := UninstallLayers(client, "demo.pvf-tree", &UninstallOptions{}); err != nil {
		t.Fatalf("UninstallLayers: %v", err)
	}
	backSHA, backSize, err := fileSHA256Of(outer)
	if err != nil {
		t.Fatal(err)
	}
	if backSHA != origSHA || backSize != origSize {
		t.Fatalf("卸载后外层没回到原样：%s/%d ≠ %s/%d", backSHA[:12], backSize, origSHA[:12], origSize)
	}
	t.Logf("** 卸载后外层逐字节回到原样（%d 字节 / %s）✅ **", backSize, backSHA[:12])
}
