package modkit

import (
	"os"
	"path/filepath"
	"testing"
)

// 本文件钉住**条目级覆盖的落盘与还原**这两件事，尤其是"一个归档上多个条目"的情形。
//
// 背景（2026-10-07 实测发现的真缺陷）：
// 一个 npk.entries 动作可以列出同一归档的多个条目，applyResourceLayer 会逐条调用
// applyNPKEntry。而备份路径只由 mod id + 归档路径决定 —— 逐条快照会互相覆盖，
// 第二个条目备份到的是"已经改过第一条"的内容，卸载只能还原到那个中间态。
//
// 实测证据（aura 归档，3 条替换）：原版 1,295,623 字节；依次替换 3 条后应为
// 1,297,980 → 1,496,342 → 1,494,576；卸载后实测 **1,496,310**（≈"改过 2 条之后"）。
// 修法：把快照提到**每归档一次**（snapshotArchiveOnce），在任何条目被改动之前完成。

// entriesTestArchive 造一个含 n 个条目的测试归档，返回路径与各条目名。
func entriesTestArchive(t *testing.T, client string, n int) (string, []string) {
	t.Helper()
	rel := "ImagePacks2/test-entries.NPK"
	full := filepath.Join(client, filepath.FromSlash(rel))
	if err := os.MkdirAll(filepath.Dir(full), 0o755); err != nil {
		t.Fatal(err)
	}
	names := make([]string, 0, n)
	entries := make([]npkTestEntry, 0, n)
	for i := 0; i < n; i++ {
		name := "sprite/entry_" + string(rune('a'+i)) + ".img"
		names = append(names, name)
		// 载荷刻意用可区分的字节，方便逐条目核对
		entries = append(entries, npkTestEntry{name, []byte{byte(i), byte(i), byte(i), byte(i)}})
	}
	if err := os.WriteFile(full, buildNPK(t, entries), 0o644); err != nil {
		t.Fatal(err)
	}
	return full, names
}

// entriesModZip 打一个"对同一归档覆盖若干条目"的 npk.entries mod。
func entriesModZip(t *testing.T, id, archive string, payloads map[string][]byte) string {
	t.Helper()
	entries := make([]map[string]any, 0, len(payloads))
	files := make([]pkgFile, 0, len(payloads))
	for _, name := range sortedKeys(payloads) {
		payload := payloads[name]
		src := "resource/" + testEntryFileName(name)
		files = append(files, pkgFile{src, payload})
		entries = append(entries, map[string]any{
			"archive": archive, "entry": name, "source": src,
			"size": len(payload), "sha256": sha256Hex(payload),
		})
	}
	manifest := map[string]any{
		"schema": 2, "id": id, "version": "1.0.0", "name": id,
		"permissions": []string{"resource.npk", "resource.index"},
		"layers": map[string]any{
			"resource": map[string]any{
				"ops": []map[string]any{{"kind": "npk.entries", "entries": entries}},
			},
		},
	}
	return buildModZip(t, manifest, files)
}

// testEntryFileName 把 NPK 内条目名压成安全的包内文件名（与 cmd/modkit 的输出口径一致）。
func testEntryFileName(entry string) string {
	out := make([]rune, 0, len(entry))
	for _, r := range entry {
		switch r {
		case '/', '\\':
			out = append(out, '_', '_')
		case ':':
			out = append(out, '_')
		default:
			out = append(out, r)
		}
	}
	return string(out)
}

// entriesModZipOps 与 entriesModZip 相同，但允许显式给出**多个** npk.entries 动作。
//
// 为什么要多个：快照表若按"每个动作一张"来放，同一归档上的第二个动作就会把
// "已改过第一个动作"的内容当原件备份 —— 缺陷只是被缩小、没有被根除。这条路径
// 必须有用例守着（2026-10-07 第二轮修复）。
func entriesModZipOps(t *testing.T, id string, ops []map[string]any, payloads map[string][]byte) string {
	t.Helper()
	files := make([]pkgFile, 0, len(payloads))
	for _, name := range sortedKeys(payloads) {
		files = append(files, pkgFile{"resource/" + testEntryFileName(name), payloads[name]})
	}
	manifest := map[string]any{
		"schema": 2, "id": id, "version": "1.0.0", "name": id,
		"permissions": []string{"resource.npk", "resource.index"},
		"layers":      map[string]any{"resource": map[string]any{"ops": ops}},
	}
	return buildModZip(t, manifest, files)
}

// entriesOp 造一个 npk.entries 动作（条目载荷取自 payloads）。
func entriesOp(archive string, names []string, payloads map[string][]byte) map[string]any {
	entries := make([]map[string]any, 0, len(names))
	for _, name := range names {
		p := payloads[name]
		entries = append(entries, map[string]any{
			"archive": archive, "entry": name,
			"source": "resource/" + testEntryFileName(name),
			"size":   len(p), "sha256": sha256Hex(p),
		})
	}
	return map[string]any{"kind": "npk.entries", "entries": entries}
}

// TestNPKEntriesMultiOpUninstallIsByteExact 钉住"**同一归档上的多个 npk.entries 动作**"
// 也只快照一次。快照表若按 op 分配，这个用例必红。
func TestNPKEntriesMultiOpUninstallIsByteExact(t *testing.T) {
	client := t.TempDir()
	const archive = "ImagePacks2/test-entries.NPK"
	full, names := entriesTestArchive(t, client, 4)

	origBytes, err := os.ReadFile(full)
	if err != nil {
		t.Fatal(err)
	}
	origSHA := sha256Hex(origBytes)

	payloads := map[string][]byte{
		names[0]: {0xA1, 0xA1, 0xA1},
		names[1]: {0xB2, 0xB2, 0xB2, 0xB2},
		names[2]: {0xC3, 0xC3, 0xC3, 0xC3, 0xC3},
		names[3]: {0xD4},
	}
	// 刻意拆成三个动作，全部落在同一个归档上。
	ops := []map[string]any{
		entriesOp(archive, []string{names[0]}, payloads),
		entriesOp(archive, []string{names[1], names[2]}, payloads),
		entriesOp(archive, []string{names[3]}, payloads),
	}
	mm, err := LoadPackage(entriesModZipOps(t, "probe.multi-op", ops, payloads), false)
	if err != nil {
		t.Fatalf("LoadPackage 失败：%v", err)
	}
	if _, err := InstallLayers(client, mm, &LayerOptions{}); err != nil {
		t.Fatalf("安装失败：%v", err)
	}
	afterInstall, err := os.ReadFile(full)
	if err != nil {
		t.Fatal(err)
	}
	if sha256Hex(afterInstall) == origSHA {
		t.Fatal("前提不成立：安装后归档内容没变")
	}
	for name, want := range payloads {
		got, err := ReadNPKEntryPayload(full, name)
		if err != nil {
			t.Fatalf("读 %s 失败：%v", name, err)
		}
		if string(got) != string(want) {
			t.Errorf("条目 %s 落位不对：%x ≠ %x", name, got, want)
		}
	}

	if _, err := UninstallLayers(client, "probe.multi-op", &UninstallOptions{}); err != nil {
		t.Fatalf("卸载失败：%v", err)
	}
	restored, err := os.ReadFile(full)
	if err != nil {
		t.Fatal(err)
	}
	if sha256Hex(restored) != origSHA {
		t.Fatalf("多动作同归档也必须逐字节还原：长度 %d（原版 %d），sha %s ≠ %s",
			len(restored), len(origBytes), sha256Hex(restored), origSHA)
	}
}

func sortedKeys(m map[string][]byte) []string {	out := make([]string, 0, len(m))
	for k := range m {
		out = append(out, k)
	}
	// 稳定顺序：让用例可复现（条目处理次序会影响"逐条覆盖"类缺陷的暴露程度）
	for i := 0; i < len(out); i++ {
		for j := i + 1; j < len(out); j++ {
			if out[j] < out[i] {
				out[i], out[j] = out[j], out[i]
			}
		}
	}
	return out
}

// TestNPKEntriesMultiEntryUninstallIsByteExact 是本次缺陷的回归护栏。
//
// 关键在"**同一归档多个条目**"：单条目时旧实现也能过（只备份一次），
// 所以用例必须 ≥2 条才能真正拦住这个 bug。
func TestNPKEntriesMultiEntryUninstallIsByteExact(t *testing.T) {
	client := t.TempDir()
	const archive = "ImagePacks2/test-entries.NPK"
	full, names := entriesTestArchive(t, client, 3)

	origBytes, err := os.ReadFile(full)
	if err != nil {
		t.Fatal(err)
	}
	origSHA := sha256Hex(origBytes)

	payloads := map[string][]byte{
		names[0]: {0x11, 0x11, 0x11, 0x11, 0x11},
		names[1]: {0x22, 0x22, 0x22, 0x22, 0x22, 0x22},
		names[2]: {0x33, 0x33, 0x33},
	}
	zipPath := entriesModZip(t, "probe.multi-entries", archive, payloads)
	mm, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatalf("LoadPackage 失败：%v", err)
	}
	if _, err := InstallLayers(client, mm, &LayerOptions{}); err != nil {
		t.Fatalf("安装失败：%v", err)
	}
	// 前提：安装确实改动了这个归档（否则下面的还原断言没有意义）。
	afterInstall, err := os.ReadFile(full)
	if err != nil {
		t.Fatal(err)
	}
	if sha256Hex(afterInstall) == origSHA {
		t.Fatal("前提不成立：安装后归档内容没变")
	}
	// 逐条目核对：三个条目都应变成包内那份。
	for name, want := range payloads {
		got, err := ReadNPKEntryPayload(full, name)
		if err != nil {
			t.Fatalf("读 %s 失败：%v", name, err)
		}
		if string(got) != string(want) {
			t.Errorf("条目 %s 落位不对：%x ≠ %x", name, got, want)
		}
	}

	if _, err := UninstallLayers(client, "probe.multi-entries", &UninstallOptions{}); err != nil {
		t.Fatalf("卸载失败：%v", err)
	}
	restored, err := os.ReadFile(full)
	if err != nil {
		t.Fatal(err)
	}
	if len(restored) != len(origBytes) {
		t.Fatalf("卸载后长度不对：%d ≠ 原版 %d（多半是把「改过一部分之后」的中间态当成了原件）",
			len(restored), len(origBytes))
	}
	if sha256Hex(restored) != origSHA {
		t.Fatalf("卸载必须逐字节还原原归档：%s ≠ %s", sha256Hex(restored), origSHA)
	}
}
