package modkit

// pvftree_zipdir_test.go —— 钉住一个**只有真包才会露头**的坑：
// `Compress-Archive`（Windows 上作者最可能用的打包方式）会写入**目录条目**，
// 而 `Package.Members()` 给的名字已被 `cleanZipName` 归一 + `path.Clean`，
// **末尾斜杠早被吃掉** —— 光看名字分不出 `pvf/pvfmod` 是目录还是文件。
//
// 后果（实测撞到）：目录条目被当成一个名叫 `pvfmod` 的**文件**解出来，
// 紧接着真实文件要建 `pvfmod\selfcheck\`，父路径已经是个文件，
// 于是 `mkdir ... : The system cannot find the path specified` —— **装不上**，
// 而且计划里会多出一条名叫 `pvfmod`、0 字节的假片段。
//
// Go 侧 `buildModZip` 默认不写目录条目，所以别的用例发现不了这条路径；
// 这里显式塞一个目录条目进去。

import (
	"os"
	"path/filepath"
	"testing"
)

func TestPVFMembersSkipsDirectoryEntries(t *testing.T) {
	inner := os.Getenv("PVF_ADDENTRY_SOURCE")
	if inner == "" {
		inner = sampleInnerPVF
	}
	if _, err := os.Stat(inner); err != nil {
		t.Skip("没有内层归档，跳过")
	}
	manifest := map[string]any{
		"schema": 2, "id": "demo.zipdir", "version": "1.0.0", "name": "目录条目样本",
		"permissions": []string{"pvf.merge"},
		"layers": map[string]any{
			"pvf": map[string]any{"ops": []map[string]any{{"kind": "tree"}}},
		},
	}
	files := []pkgFile{
		// 目录条目（名字以 / 结尾）—— 正是 Compress-Archive 会写出来的形态
		{"pvf/pvfmod/", nil},
		{"pvf/pvfmod/selfcheck/", nil},
		{"pvf/pvfmod/selfcheck/real.txt", mkCells(t, 10, 0x33)},
	}
	zipPath := buildModZip(t, manifest, files)

	pkg, err := OpenPackage(zipPath, false)
	if err != nil {
		t.Fatal(err)
	}
	defer pkg.Close()
	frags, err := PVFMembers(pkg)
	if err != nil {
		t.Fatalf("PVFMembers: %v", err)
	}
	for _, f := range frags {
		t.Logf("  片段：%s（%d 字节）", f.PVFPath, f.Size)
	}
	if len(frags) != 1 {
		t.Fatalf("应只列出 1 条真片段，实为 %d 条（目录条目被当成片段了）", len(frags))
	}
	if frags[0].PVFPath != "pvfmod/selfcheck/real.txt" {
		t.Fatalf("片段路径不对：%q", frags[0].PVFPath)
	}
	// 解到磁盘也必须成功（父路径不会被建成文件）
	dst := filepath.Join(t.TempDir(), "out")
	if _, n, err := MaterializePVFTree(pkg, dst); err != nil {
		t.Fatalf("MaterializePVFTree: %v", err)
	} else if n != 1 {
		t.Fatalf("解出 %d 个文件，期望 1", n)
	}
	if _, err := os.Stat(filepath.Join(dst, "pvfmod", "selfcheck", "real.txt")); err != nil {
		t.Fatalf("解出的片段不在：%v", err)
	}
}
