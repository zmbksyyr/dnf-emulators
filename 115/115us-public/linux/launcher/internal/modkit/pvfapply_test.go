package modkit

// pvfapply_test.go —— 单趟多片段落位（覆盖 + 织入混合，包含"同一块里多次追加"）。

import (
	"bytes"
	"encoding/binary"
	"os"
	"path/filepath"
	"testing"
)

// pvfReadEntryAt 独立地按路径把一条条目读出来（用最小视图，不整档驻留）。
func pvfReadEntryAt(t *testing.T, archive, want string) ([]byte, bool) {
	t.Helper()
	v, closeSrc, err := openPVFView(archive)
	if err != nil {
		t.Fatal(err)
	}
	defer closeSrc()
	idx, ok := v.pvfPathIndex()[pvfNormalizePath(want)]
	if !ok {
		return nil, false
	}
	rec := v.table[idx*pvfFileItemSize:]
	chunk := int(int32(binary.LittleEndian.Uint32(rec[8:12])))
	dataOff := int(int32(binary.LittleEndian.Uint32(rec[12:16])))
	dataSize := int(int32(binary.LittleEndian.Uint32(rec[16:20])))
	start, end := v.groupStart(chunk), v.groupEnd(chunk)
	f, err := os.Open(archive)
	if err != nil {
		t.Fatal(err)
	}
	defer f.Close()
	packed := make([]byte, end-start)
	if _, err := f.ReadAt(packed, v.bodyOff+int64(start)); err != nil {
		t.Fatal(err)
	}
	pvfDecryptProtected("mAIn", packed)
	data, err := pvfInflate(packed)
	if err != nil {
		t.Fatal(err)
	}
	return append([]byte(nil), data[dataOff:dataOff+dataSize]...), true
}

func mkCells(t *testing.T, n int, tag byte) []byte {
	t.Helper()
	if n%5 != 0 {
		t.Fatalf("单元数必须是 5 的倍数")
	}
	b := make([]byte, n)
	for i := range b {
		b[i] = tag
	}
	return b
}

// TestApplyPVFEditsMixedCoverAndWeave：一次调用里同时有覆盖与织入，
// 且**同一块里被追加多次**（最后一块既有覆盖又有织入）。
func TestApplyPVFEditsMixedCoverAndWeave(t *testing.T) {
	src := pvfFixture(t) // Dir/a.stk 在第 0 块，Dir/b.stk 在第 1 块
	raw, err := os.ReadFile(src)
	if err != nil {
		t.Fatal(err)
	}
	coverA := mkCells(t, 10, 0xA1)
	coverB := mkCells(t, 15, 0xB2)
	woven1 := mkCells(t, 5, 0xC3)
	woven2 := mkCells(t, 20, 0xD4)

	dst := filepath.Join(t.TempDir(), "applied.pvf")
	res, err := ApplyPVFEdits(src, dst, []PVFEdit{
		{Path: "Dir/a.stk", Cells: coverA},
		{Path: "Dir/b.stk", Cells: coverB},
		{Path: "Dir/new1.stk", Cells: woven1},
		{Path: "dir/new2.stk", Cells: woven2},
	})
	if err != nil {
		t.Fatalf("ApplyPVFEdits: %v", err)
	}
	t.Logf("覆盖 %d / 织入 %d / 被重压的块 %d", res.Covered, res.Woven, res.TouchedChunks)
	if res.Covered != 2 || res.Woven != 2 {
		t.Fatalf("计数不对：覆盖 %d（期望 2）/ 织入 %d（期望 2）", res.Covered, res.Woven)
	}
	if res.TouchedChunks != 2 {
		t.Fatalf("应重压 2 块（第 0 块被覆盖、第 1 块被覆盖+织入），实为 %d", res.TouchedChunks)
	}

	out, err := os.ReadFile(dst)
	if err != nil {
		t.Fatal(err)
	}
	hdr := func(b []byte) (int, int, int, int, int) {
		h := append([]byte(nil), b[:pvfHeaderSize]...)
		pvfDecryptProtected("iNfO", h)
		return int(int32(binary.LittleEndian.Uint32(h[24:28]))),
			int(int32(binary.LittleEndian.Uint32(h[32:36]))),
			int(int32(binary.LittleEndian.Uint32(h[36:40]))),
			int(int32(binary.LittleEndian.Uint32(h[40:44]))),
			int(int32(binary.LittleEndian.Uint32(h[44:48])))
	}
	of, _, og, oh, _ := hdr(raw)
	nf, nb, ng, nh, _ := hdr(out)
	if nf != of+2 {
		t.Fatalf("条目数 = %d，期望 %d（原 %d + 织入 2）", nf, of+2, of)
	}
	if ng != og || nh != oh {
		t.Fatalf("组数/哈希流长度不该变：%d/%d → %d/%d", og, oh, ng, nh)
	}
	if nb != len(out)-int(v2BodyOff(t, out)) {
		t.Fatalf("bodySize 与产物长度不自洽")
	}
	// 哈希流逐字节相同
	oldHash := pvfHeaderSize + of*pvfFileItemSize
	newHash := pvfHeaderSize + nf*pvfFileItemSize
	if !bytes.Equal(raw[oldHash:oldHash+oh], out[newHash:newHash+oh]) {
		t.Fatal("哈希流被改动")
	}
	// 读回：两条覆盖的是新内容、两条织入的在、原有第三条（Dir/c.stk 之类）没被碰
	for _, tc := range []struct {
		path string
		want []byte
	}{
		{"Dir/a.stk", coverA},
		{"Dir/b.stk", coverB},
		{"Dir/new1.stk", woven1},
		{"dir/new2.stk", woven2},
	} {
		got, ok := pvfReadEntryAt(t, dst, tc.path)
		if !ok {
			t.Fatalf("%s 读不到", tc.path)
		}
		if !bytes.Equal(got, tc.want) {
			t.Fatalf("%s 内容不对：%x ≠ %x", tc.path, got, tc.want)
		}
	}
}

// v2BodyOff 只是给上面那条自洽断言取 body 起始偏移。
func v2BodyOff(t *testing.T, raw []byte) int64 {
	t.Helper()
	h := append([]byte(nil), raw[:pvfHeaderSize]...)
	pvfDecryptProtected("iNfO", h)
	fc := int(int32(binary.LittleEndian.Uint32(h[24:28])))
	gc := int(int32(binary.LittleEndian.Uint32(h[36:40])))
	hs := int(int32(binary.LittleEndian.Uint32(h[40:44])))
	ns := int(int32(binary.LittleEndian.Uint32(h[44:48])))
	return int64(pvfHeaderSize + fc*pvfFileItemSize + hs + ns + gc*pvfGroupItemSize)
}

func TestApplyPVFEditsRefusals(t *testing.T) {
	src := pvfFixture(t)
	dst := filepath.Join(t.TempDir(), "x.pvf")
	if _, err := ApplyPVFEdits(src, dst, nil); err == nil {
		t.Fatal("空片段表必须被拒绝")
	}
	if _, err := ApplyPVFEdits(src, dst, []PVFEdit{{Path: "Dir/a.stk", Cells: mkCells(t, 5, 1)}, {Path: "dir/A.STK", Cells: mkCells(t, 5, 2)}}); err == nil {
		t.Fatal("同一次调用里重复路径（归一后相同）必须被拒绝")
	}
	if _, err := ApplyPVFEdits(src, dst, []PVFEdit{{Path: "Dir/x.stk", Cells: make([]byte, 7)}}); err == nil {
		t.Fatal("非 5 字节对齐必须被拒绝")
	}
	if _, err := os.Stat(dst); err == nil {
		t.Fatal("被拒绝的调用不该留下输出文件")
	}
}

// TestApplyPVFEditsOnRealArchive：真档单趟（默认跳过）。
// 一条覆盖（换成它自己的原内容）+ 一条织入，断言一趟完成、计数正确、结构自洽。
func TestApplyPVFEditsOnRealArchive(t *testing.T) {
	src := os.Getenv("PVF_ADDENTRY_SOURCE")
	dst := os.Getenv("PVF_ADDENTRY_OUT")
	entry := os.Getenv("PVF_REPLACE_ENTRY")
	if src == "" || dst == "" || entry == "" {
		t.Skip("未设 PVF_ADDENTRY_SOURCE / PVF_ADDENTRY_OUT / PVF_REPLACE_ENTRY")
	}
	_ = os.Remove(dst)
	orig, ok := pvfReadEntryAt(t, src, entry)
	if !ok {
		t.Fatalf("真档里没有这条：%s", entry)
	}
	t.Logf("覆盖目标 %s：%d 字节（换成它自己的原内容，只验结构不验语义）", entry, len(orig))
	woven := mkCells(t, 10, 0x5A)

	res, err := ApplyPVFEdits(src, dst, []PVFEdit{
		{Path: entry, Cells: orig},
		{Path: "pvfmod/selfcheck/applied.txt", Cells: woven},
	})
	if err != nil {
		t.Fatalf("ApplyPVFEdits: %v", err)
	}
	t.Logf("覆盖 %d / 织入 %d / 被重压的块 %d", res.Covered, res.Woven, res.TouchedChunks)
	if res.Covered != 1 || res.Woven != 1 {
		t.Fatalf("计数不对：%d / %d", res.Covered, res.Woven)
	}
	// 读回：覆盖的那条内容不变（换成了它自己），织入的那条内容正确
	gotCover, ok := pvfReadEntryAt(t, dst, entry)
	if !ok || !bytes.Equal(gotCover, orig) {
		t.Fatalf("覆盖后读回不一致（ok=%v len=%d/%d）", ok, len(gotCover), len(orig))
	}
	gotWoven, ok := pvfReadEntryAt(t, dst, "pvfmod/selfcheck/applied.txt")
	if !ok || !bytes.Equal(gotWoven, woven) {
		t.Fatalf("织入的条目读回不一致（ok=%v）", ok)
	}
	in, _ := os.Stat(src)
	out, _ := os.Stat(dst)
	t.Logf("真档 %d 字节 → 产物 %d 字节（差 %+d）；一趟完成 ✅", in.Size(), out.Size(), out.Size()-in.Size())
}
