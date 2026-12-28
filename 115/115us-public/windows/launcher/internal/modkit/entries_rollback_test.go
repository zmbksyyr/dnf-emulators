package modkit

import (
	"os"
	"testing"
)

// 本文件钉住**中途失败的回滚**：一层里"第一条成功、第二条失败"时，
// 第一条已经落盘的改动必须被还原，注册表也不能留下"没装成的 mod"。
//
// 背景（2026-10-07 实测发现的真缺陷）：
// InstallLayers 里四个层调用点都写成
//
//	entries, err := applyXxxLayer(...)
//	if err != nil { return rollback(err) }   // ← entries 被丢掉
//	done = append(done, entries...)
//
// 而层契约是"返回本层**已成功落地**的条目 + error"。于是只要某层出现
// "第一条成功、第二条失败"，第一条的改动就永远不会被回滚：
// 实测 npk.entries 第二条条目不存在时，归档被留在半改状态（1295623 → 239367 字节）、
// 注册表还留着一条记录。pvf 层更糟 —— Script.pvf 换掉了、sk.dat 失败。
//
// 修法：把 done = append(...) 提到 err 判断之前；并在全新安装失败时摘掉注册表记录
//（同版本重装失败要保留记录，那时盘上还有上一次装好的落位）。

func TestFailedInstallRollsBackAppliedEntriesAndRegistry(t *testing.T) {
	client := t.TempDir()
	const archive = "ImagePacks2/test-entries.NPK"
	full, names := entriesTestArchive(t, client, 3)

	origBytes, err := os.ReadFile(full)
	if err != nil {
		t.Fatal(err)
	}
	origSHA := sha256Hex(origBytes)

	const id = "probe.rollback"
	// 第一条：真实存在的条目（会成功）；第二条：归档里**不存在**（必然失败）
	payloads := map[string][]byte{
		names[0]:                    {0x78, 0x9C, 0x01, 0x02, 0x03},
		"sprite/does/not/exist.img": {0x78, 0x9C, 0x07, 0x07},
	}
	ops := []map[string]any{{
		"kind": "npk.entries",
		"entries": []map[string]any{
			{"archive": archive, "entry": names[0], "source": "resource/" + testEntryFileName(names[0]),
				"size": len(payloads[names[0]]), "sha256": sha256Hex(payloads[names[0]])},
			{"archive": archive, "entry": "sprite/does/not/exist.img",
				"source": "resource/" + testEntryFileName("sprite/does/not/exist.img"),
				"size":   len(payloads["sprite/does/not/exist.img"]),
				"sha256": sha256Hex(payloads["sprite/does/not/exist.img"])},
		},
	}}
	mm, err := LoadPackage(entriesModZipOps(t, id, ops, payloads), false)
	if err != nil {
		t.Fatalf("LoadPackage 失败：%v", err)
	}

	if _, err := InstallLayers(client, mm, &LayerOptions{}); err == nil {
		t.Fatal("第二条条目不存在时必须让安装失败")
	}

	// ① 归档必须逐字节回到原样（第一条的改动要回滚掉）
	after, err := os.ReadFile(full)
	if err != nil {
		t.Fatal(err)
	}
	if sha256Hex(after) != origSHA {
		t.Fatalf("中途失败必须回滚已落地的条目：sha %s ≠ 原始 %s（长度 %d vs %d）",
			sha256Hex(after), origSHA, len(after), len(origBytes))
	}

	// ② 注册表不能留下记录（否则"没装成的 mod"会显示成已装）
	reg, err := LoadRegistry(client)
	if err != nil {
		t.Fatalf("读注册表失败：%v", err)
	}
	if rec := reg.find(id); rec != nil {
		t.Fatalf("全新安装失败后注册表不该有记录：%+v", rec)
	}
}
