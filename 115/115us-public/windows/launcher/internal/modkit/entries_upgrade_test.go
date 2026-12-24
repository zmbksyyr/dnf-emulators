package modkit

import (
	"os"
	"testing"
)

// 本文件钉住**条目级覆盖的升级路径**：同 id 装 v1 → 装 v2（升级）→ 卸载。
//
// 为什么单独测这一条：升级的开工程序是"**先按备份把旧条目还原，再按新清单重放**"，
// 而 applyResourceLayer 的"每归档只快照一次"正好横在这条路上 —— 如果升级时快照被
// 算在"已经改过 v1"的状态上，卸载就只能回到 v1 那份，最初字节永久丢失。
// 2026-10-07 的实测（aura 归档）显示这条路径是对的；这里把它变成常驻护栏。

// upgradeModZip 造一个指定 id/version 的 npk.entries 包。
func upgradeModZip(t *testing.T, id, version, archive string, payloads map[string][]byte) string {
	t.Helper()
	entries := make([]map[string]any, 0, len(payloads))
	files := make([]pkgFile, 0, len(payloads))
	for _, name := range sortedKeys(payloads) {
		p := payloads[name]
		src := "resource/" + testEntryFileName(name)
		files = append(files, pkgFile{src, p})
		entries = append(entries, map[string]any{
			"archive": archive, "entry": name, "source": src,
			"size": len(p), "sha256": sha256Hex(p),
		})
	}
	manifest := map[string]any{
		"schema": 2, "id": id, "version": version, "name": id,
		"permissions": []string{"resource.npk", "resource.index"},
		"layers": map[string]any{
			"resource": map[string]any{
				"ops": []map[string]any{{"kind": "npk.entries", "entries": entries}},
			},
		},
	}
	return buildModZip(t, manifest, files)
}

func TestNPKEntriesUpgradeUninstallReturnsToPristine(t *testing.T) {
	client := t.TempDir()
	const archive = "ImagePacks2/test-entries.NPK"
	full, names := entriesTestArchive(t, client, 4)

	origBytes, err := os.ReadFile(full)
	if err != nil {
		t.Fatal(err)
	}
	origSHA := sha256Hex(origBytes)

	const id = "probe.upgrade"
	v1 := map[string][]byte{names[0]: {0x78, 0x9C, 0x01, 0x02, 0x03}}
	v2 := map[string][]byte{
		names[0]: {0x78, 0x9C, 0x09, 0x09, 0x09, 0x09},
		names[1]: {0x78, 0x9C, 0xAA, 0xBB},
	}

	// —— 装 v1 ——
	mm1, err := LoadPackage(upgradeModZip(t, id, "1.0.0", archive, v1), false)
	if err != nil {
		t.Fatalf("LoadPackage v1 失败：%v", err)
	}
	if _, err := InstallLayers(client, mm1, &LayerOptions{}); err != nil {
		t.Fatalf("装 v1 失败：%v", err)
	}
	afterV1, err := os.ReadFile(full)
	if err != nil {
		t.Fatal(err)
	}
	v1SHA := sha256Hex(afterV1)

	// —— 升级到 v2 ——
	mm2, err := LoadPackage(upgradeModZip(t, id, "2.0.0", archive, v2), false)
	if err != nil {
		t.Fatalf("LoadPackage v2 失败：%v", err)
	}
	if _, err := InstallLayers(client, mm2, &LayerOptions{}); err != nil {
		t.Fatalf("升级到 v2 失败：%v", err)
	}
	afterV2, err := os.ReadFile(full)
	if err != nil {
		t.Fatal(err)
	}
	if sha256Hex(afterV2) == v1SHA {
		t.Fatal("前提不成立：升级后归档内容没变")
	}
	// v2 的两个条目都必须真的落位（升级是"先还原再重放"，漏放就说明重放没跑全）。
	for name, want := range v2 {
		got, err := ReadNPKEntryPayload(full, name)
		if err != nil {
			t.Fatalf("读 %s 失败：%v", name, err)
		}
		if string(got) != string(want) {
			t.Errorf("升级后条目 %s 不是 v2 的内容：%x ≠ %x", name, got, want)
		}
	}

	// —— 卸载：必须回到**最初**那份，而不是 v1 那份 ——
	if _, err := UninstallLayers(client, id, &UninstallOptions{}); err != nil {
		t.Fatalf("卸载失败：%v", err)
	}
	restored, err := os.ReadFile(full)
	if err != nil {
		t.Fatal(err)
	}
	if sha256Hex(restored) != origSHA {
		t.Fatalf("升级后卸载必须还原到最初字节：sha %s ≠ 最初 %s（长度 %d vs %d）",
			sha256Hex(restored), origSHA, len(restored), len(origBytes))
	}
}
