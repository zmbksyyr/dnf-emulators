package modkit

import (
	"bytes"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// 本文件钉住"同 id 升级"的语义。
//
// 背景（2026-10-06 实测到的自相矛盾）：计划里对已装的同 id 会打印
// "将被视为升级，旧条目按备份还原后重放"，但 planClient 的 file.add 分支照样按
// "目标已存在且内容不同 → 阻断"判决，于是同一份输出里既有"按升级处理"又有
// "file.add 不允许覆盖"；exe.patch 同理（现场是旧版本打过的补丁，对不上"原始 EXE"——
// 那一处 2026-10-06「去除 hash 校验」之后不再是阻断理由，但它仍然是"必须先还原再重放"
// 的最强理由：现场既不是原版、也不是新版要打的那一份）。而 InstallLayers 事实上**从来没有**
// 还原过旧条目。
//
// 修法：计划把"目标已被本 mod 自己占用"的步骤标成可执行（升级接管旧落位），
// InstallLayers 在开工时真的先按备份还原旧条目再重放。

// upgradeManifest 造一份 client 层 file.add 的清单；payload 变了 → 清单指纹也变。
func upgradeManifest(id string, version string, target string, payload []byte) map[string]any {
	return map[string]any{
		"schema": Schema2, "id": id, "version": version, "name": "升级测试",
		"permissions": []string{PermFileWrite},
		"layers": map[string]any{"client": map[string]any{"ops": []map[string]any{{
			"kind": KindFileAdd, "target": target, "source": "client/payload.bin",
			"size": len(payload), "sha256": shaHex(payload),
		}}}},
	}
}

// TestUpgradeFileAddRevertsThenReplays 是修复的主用例：
// v1 落位 a.txt，v2 用**不同内容**的 file.add 覆盖同一个目标 —— 必须成功，而不是被阻断。
func TestUpgradeFileAddRevertsThenReplays(t *testing.T) {
	client := t.TempDir()
	v1 := []byte("version-one\n")
	v2 := []byte("version-two\n")

	zip1 := buildModZip(t, upgradeManifest("up.mod", "1.0.0", "up/a.txt", v1),
		[]pkgFile{{"client/payload.bin", v1}})
	m1, err := LoadPackage(zip1, false)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := InstallLayers(client, m1, &LayerOptions{}); err != nil {
		t.Fatalf("v1 安装失败：%v", err)
	}

	zip2 := buildModZip(t, upgradeManifest("up.mod", "2.0.0", "up/a.txt", v2),
		[]pkgFile{{"client/payload.bin", v2}})
	m2, err := LoadPackage(zip2, false)
	if err != nil {
		t.Fatal(err)
	}

	// 计划不该被阻断，且必须明说这是升级。
	reg, err := LoadRegistry(client)
	if err != nil {
		t.Fatal(err)
	}
	plan, err := BuildLayerPlanWithRoot(m2, client, reg, "")
	if err != nil {
		t.Fatal(err)
	}
	if plan.Blocked() {
		t.Fatalf("同 id 升级不该被阻断：%s", strings.Join(plan.Conflicts, "；"))
	}
	if plan.UpgradeFrom != "1.0.0" {
		t.Fatalf("计划没识别出升级（UpgradeFrom=%q）", plan.UpgradeFrom)
	}
	if !strings.Contains(strings.Join(plan.Format(), "\n"), "升级") {
		t.Fatal("计划输出里没有说明这是升级")
	}

	res, err := InstallLayers(client, m2, &LayerOptions{})
	if err != nil {
		t.Fatalf("升级安装失败：%v", err)
	}
	got, err := os.ReadFile(filepath.Join(client, "up", "a.txt"))
	if err != nil || !bytes.Equal(got, v2) {
		t.Fatalf("升级后内容不对：%q err=%v", got, err)
	}
	if !strings.Contains(strings.Join(res.Lines, "\n"), "已还原旧条目") {
		t.Fatalf("升级过程没有还原旧条目：%v", res.Lines)
	}

	// 卸载必须按 v2 的凭据还原到"原本不存在"（而不是留下 v1 的备份态）。
	if _, err := UninstallLayers(client, "up.mod", &UninstallOptions{}); err != nil {
		t.Fatalf("升级后卸载失败：%v", err)
	}
	if _, err := os.Stat(filepath.Join(client, "up", "a.txt")); !os.IsNotExist(err) {
		t.Fatal("卸载后文件仍在")
	}
	if reg2, err := LoadRegistry(client); err != nil {
		t.Fatal(err)
	} else if reg2.find("up.mod") != nil {
		t.Fatal("卸载后注册表里仍有记录")
	}
}

// TestUpgradeDropsEntriesNewVersionNoLongerDeclares 钉住"旧版本落位、新版本不再声明"
// 的条目也要跟着退场：否则它会永远留在盘上，且卸载时无人认领。
func TestUpgradeDropsEntriesNewVersionNoLongerDeclares(t *testing.T) {
	client := t.TempDir()
	m1 := map[string]any{
		"schema": Schema2, "id": "drop.mod", "version": "1", "name": "n",
		"permissions": []string{PermFileWrite},
		"layers": map[string]any{"client": map[string]any{"ops": []map[string]any{
			{"kind": KindFileAdd, "target": "keep.txt", "source": "client/keep.bin",
				"size": 5, "sha256": shaHex([]byte("keep1"))},
			{"kind": KindFileAdd, "target": "gone.txt", "source": "client/gone.bin",
				"size": 5, "sha256": shaHex([]byte("gone1"))},
		}}},
	}
	zip1 := buildModZip(t, m1, []pkgFile{
		{"client/keep.bin", []byte("keep1")},
		{"client/gone.bin", []byte("gone1")},
	})
	mm1, err := LoadPackage(zip1, false)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := InstallLayers(client, mm1, &LayerOptions{}); err != nil {
		t.Fatalf("v1 安装失败：%v", err)
	}

	// v2：keep.txt 内容变了，gone.txt 不再声明。
	m2 := map[string]any{
		"schema": Schema2, "id": "drop.mod", "version": "2", "name": "n",
		"permissions": []string{PermFileWrite},
		"layers": map[string]any{"client": map[string]any{"ops": []map[string]any{
			{"kind": KindFileAdd, "target": "keep.txt", "source": "client/keep.bin",
				"size": 5, "sha256": shaHex([]byte("keep2"))},
		}}},
	}
	zip2 := buildModZip(t, m2, []pkgFile{{"client/keep.bin", []byte("keep2")}})
	mm2, err := LoadPackage(zip2, false)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := InstallLayers(client, mm2, &LayerOptions{}); err != nil {
		t.Fatalf("升级安装失败：%v", err)
	}
	if got, _ := os.ReadFile(filepath.Join(client, "keep.txt")); string(got) != "keep2" {
		t.Fatalf("新版本内容没落上：%q", got)
	}
	if _, err := os.Stat(filepath.Join(client, "gone.txt")); !os.IsNotExist(err) {
		t.Fatal("新版本不再声明的旧条目没被撤掉")
	}
}

// TestUpgradeExePatchRestoresThenRepatches 钉住"带 exe.patch 的包能升级"。
//
// 旧版本已经改过 EXE，现场哈希既不等于原始 EXE、也不等于新补丁的期望值：
// 必须先按备份还原原始 EXE，新补丁的逐处 before 字节才可能对得上
// （2026-10-06 之前这里还有一道"整文件哈希门"，现在只剩字节比对这一条判据）。
func TestUpgradeExePatchRestoresThenRepatches(t *testing.T) {
	client := t.TempDir()
	pristine := bytes.Repeat([]byte{0xAA}, 64)
	if err := os.WriteFile(filepath.Join(client, "DFO.exe"), pristine, 0o644); err != nil {
		t.Fatal(err)
	}
	exeManifest := func(version string, after string) map[string]any {
		return map[string]any{
			"schema": Schema2, "id": "exe.mod", "version": version, "name": "n",
			"permissions": []string{PermExePatch, PermFileWrite},
			"layers": map[string]any{"client": map[string]any{"ops": []map[string]any{{
				"kind": KindExePatch, "target": "DFO.exe",
				"sourceSHA256": shaHex(pristine),
				"patches":      []map[string]any{{"offset": 0, "before": "aa", "after": after}},
			}}}},
		}
	}
	zip1 := buildModZip(t, exeManifest("1", "bb"), []pkgFile{{"client/note.txt", []byte("v1")}})
	m1, err := LoadPackage(zip1, false)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := InstallLayers(client, m1, &LayerOptions{}); err != nil {
		t.Fatalf("v1 补丁安装失败：%v", err)
	}
	if got, _ := os.ReadFile(filepath.Join(client, "DFO.exe")); got[0] != 0xBB {
		t.Fatalf("v1 补丁没生效：%x", got[0])
	}

	zip2 := buildModZip(t, exeManifest("2", "cc"), []pkgFile{{"client/note.txt", []byte("v2")}})
	m2, err := LoadPackage(zip2, false)
	if err != nil {
		t.Fatal(err)
	}
	reg, err := LoadRegistry(client)
	if err != nil {
		t.Fatal(err)
	}
	plan, err := BuildLayerPlanWithRoot(m2, client, reg, "")
	if err != nil {
		t.Fatal(err)
	}
	if plan.Blocked() {
		t.Fatalf("同 id 的 exe.patch 升级被阻断：%s", strings.Join(plan.Conflicts, "；"))
	}
	if _, err := InstallLayers(client, m2, &LayerOptions{}); err != nil {
		t.Fatalf("v2 补丁升级失败：%v", err)
	}
	got, _ := os.ReadFile(filepath.Join(client, "DFO.exe"))
	if got[0] != 0xCC {
		t.Fatalf("v2 补丁没生效：%x", got[0])
	}

	// 卸载要**逐字节**还原成原始 EXE。
	if _, err := UninstallLayers(client, "exe.mod", &UninstallOptions{}); err != nil {
		t.Fatalf("卸载失败：%v", err)
	}
	back, err := os.ReadFile(filepath.Join(client, "DFO.exe"))
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(back, pristine) {
		t.Fatal("卸载后 EXE 没有逐字节还原")
	}
}

// TestUpgradeRefusedWhenFileChangedByThirdParty 是升级的**安全边界**：
// 目标被第三方改过（既不是我们装的、也不是原状）时，还原必须失败并让整次升级停下，
// 绝不能拿备份把别人的改动抹掉。
func TestUpgradeRefusedWhenFileChangedByThirdParty(t *testing.T) {
	client := t.TempDir()
	v1 := []byte("version-one\n")
	zip1 := buildModZip(t, upgradeManifest("up2.mod", "1", "up2/a.txt", v1),
		[]pkgFile{{"client/payload.bin", v1}})
	m1, err := LoadPackage(zip1, false)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := InstallLayers(client, m1, &LayerOptions{}); err != nil {
		t.Fatal(err)
	}
	// 第三方改了它。
	if err := os.WriteFile(filepath.Join(client, "up2", "a.txt"), []byte("someone else\n"), 0o644); err != nil {
		t.Fatal(err)
	}

	v2 := []byte("version-two\n")
	zip2 := buildModZip(t, upgradeManifest("up2.mod", "2", "up2/a.txt", v2),
		[]pkgFile{{"client/payload.bin", v2}})
	m2, err := LoadPackage(zip2, false)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := InstallLayers(client, m2, &LayerOptions{}); err == nil {
		t.Fatal("现场被第三方改动时升级应被拒绝")
	}
	got, _ := os.ReadFile(filepath.Join(client, "up2", "a.txt"))
	if string(got) != "someone else\n" {
		t.Fatalf("第三方改动被抹掉了：%q", got)
	}
}

// TestSameFingerprintReinstallKeepsBlockingThirdPartyChange 钉住"没换版本 ≠ 升级"：
// 同一份清单重装时，若目标被第三方改成别的内容，仍然必须阻断（不许借"重装"覆盖）。
func TestSameFingerprintReinstallKeepsBlockingThirdPartyChange(t *testing.T) {
	client := t.TempDir()
	payload := []byte("v1\n")
	zipPath := buildModZip(t, upgradeManifest("same.mod", "1", "same/a.txt", payload),
		[]pkgFile{{"client/payload.bin", payload}})
	m, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := InstallLayers(client, m, &LayerOptions{}); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(client, "same", "a.txt"), []byte("third party\n"), 0o644); err != nil {
		t.Fatal(err)
	}

	m2, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatal(err)
	}
	reg, err := LoadRegistry(client)
	if err != nil {
		t.Fatal(err)
	}
	plan, err := BuildLayerPlanWithRoot(m2, client, reg, "")
	if err != nil {
		t.Fatal(err)
	}
	if plan.UpgradeFrom != "" {
		t.Fatal("清单指纹相同，不该被当成升级")
	}
	if !plan.Blocked() {
		t.Fatal("同清单重装遇到第三方改动时应当阻断")
	}
	if _, err := InstallLayers(client, m2, &LayerOptions{}); err == nil {
		t.Fatal("同清单重装遇到第三方改动时应当拒绝安装")
	}
	got, _ := os.ReadFile(filepath.Join(client, "same", "a.txt"))
	if string(got) != "third party\n" {
		t.Fatalf("第三方改动被抹掉了：%q", got)
	}
}
