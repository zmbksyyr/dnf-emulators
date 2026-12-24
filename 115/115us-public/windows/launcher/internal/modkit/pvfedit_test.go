package modkit

// pvfedit_test.go —— 内层 PVF「按路径覆盖」的往返验证。
//
// 覆盖与织入的差别在判据上很具体：**覆盖不该碰名字段**（串池不变），
// 而织入必然要重压串池。所以这里有一条"名字段逐字节相同"的硬断言。

import (
	"bytes"
	"encoding/binary"
	"io"
	"os"
	"path/filepath"
	"testing"
)

func TestReplacePVFEntrySyntheticRoundTrip(t *testing.T) {
	src := pvfFixture(t)
	raw, err := os.ReadFile(src)
	if err != nil {
		t.Fatal(err)
	}
	// 先看清原来那条的内容与所属块
	v, closeSrc, err := openPVFView(src)
	if err != nil {
		t.Fatal(err)
	}
	idx, ok := v.pvfPathIndex()["dir/a.stk"]
	if !ok {
		t.Fatalf("样本里找不到 dir/a.stk，现有：%v", v.pvfPathIndex())
	}
	chunk := int(int32(binary.LittleEndian.Uint32(v.table[idx*pvfFileItemSize+8 : idx*pvfFileItemSize+12])))
	closeSrc()

	script := []byte{7, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0}
	dst := filepath.Join(t.TempDir(), "replaced.pvf")
	if err := ReplacePVFEntry(src, dst, "Dir/a.stk", script); err != nil {
		t.Fatalf("ReplacePVFEntry: %v", err)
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
	of, ob, og, oh, on := hdr(raw)
	nf, nb, ng, nh, nn := hdr(out)
	if nf != of || ng != og || nh != oh {
		t.Fatalf("覆盖不该改条目数/组数/哈希流长度：%d/%d/%d → %d/%d/%d", of, og, oh, nf, ng, nh)
	}
	if nn != on {
		t.Fatalf("覆盖不该改名字段长度（串池不变）：%d → %d", on, nn)
	}
	// 文件表：只有目标那条的后两个字段变（dataOffset/dataSize）
	oldTable := raw[pvfHeaderSize : pvfHeaderSize+of*pvfFileItemSize]
	newTable := out[pvfHeaderSize : pvfHeaderSize+nf*pvfFileItemSize]
	recOff := idx * pvfFileItemSize
	for i := 0; i < len(oldTable); i++ {
		if i >= recOff+12 && i < recOff+20 {
			continue
		}
		if oldTable[i] != newTable[i] {
			t.Fatalf("文件表第 %d 字节被改动（不在目标记录的可改区间内）", i)
		}
	}
	// 哈希流与名字段：逐字节相同
	oldHash := pvfHeaderSize + of*pvfFileItemSize
	newHash := pvfHeaderSize + nf*pvfFileItemSize
	if !bytes.Equal(raw[oldHash:oldHash+oh], out[newHash:newHash+nh]) {
		t.Fatal("哈希流被改动")
	}
	oldName := oldHash + oh
	newName := newHash + nh
	if !bytes.Equal(raw[oldName:oldName+on], out[newName:newName+nn]) {
		t.Fatal("名字段（串池）被改动 —— 覆盖不该碰它")
	}
	// 组表：目标块之前逐字节相同；累计末尾整体平移
	oldGroup := oldName + on
	newGroup := newName + nn
	ogb := raw[oldGroup : oldGroup+og*pvfGroupItemSize]
	ngb := out[newGroup : newGroup+ng*pvfGroupItemSize]
	if !bytes.Equal(ogb[:chunk*pvfGroupItemSize], ngb[:chunk*pvfGroupItemSize]) {
		t.Fatal("目标块之前的组表记录被改动")
	}
	ogp := append([]byte(nil), ogb...)
	pvfDecryptProtected("Gidx", ogp)
	ngp := append([]byte(nil), ngb...)
	pvfDecryptProtected("Gidx", ngp)
	delta := nb - ob
	for i := chunk; i < og; i++ {
		o := int(int32(binary.LittleEndian.Uint32(ogp[i*pvfGroupItemSize:])))
		n := int(int32(binary.LittleEndian.Uint32(ngp[i*pvfGroupItemSize:])))
		if n != o+delta {
			t.Fatalf("第 %d 组的累计末尾没按 delta=%d 平移：%d → %d", i, delta, o, n)
		}
	}
	// originalSize 必须 = 原 originalSize + 新脚本长度（不是拿压缩长度去推）
	oldOrig := int(int32(binary.LittleEndian.Uint32(ogp[chunk*pvfGroupItemSize+4:])))
	if got := int(int32(binary.LittleEndian.Uint32(ngp[chunk*pvfGroupItemSize+4:]))); got != oldOrig+len(script) {
		t.Fatalf("目标块 originalSize 不对：%d，期望 %d（原 %d + 新脚本 %d）", got, oldOrig+len(script), oldOrig, len(script))
	}
	// body：目标块之前、之后都逐字节相同
	oldBody := oldGroup + og*pvfGroupItemSize
	newBody := newGroup + ng*pvfGroupItemSize
	start, end := v.groupStart(chunk), v.groupEnd(chunk)
	if !bytes.Equal(raw[oldBody:oldBody+start], out[newBody:newBody+start]) {
		t.Fatal("目标块之前的 body 被改动")
	}
	if !bytes.Equal(raw[oldBody+end:oldBody+ob], out[newBody+int(int32(binary.LittleEndian.Uint32(ngp[chunk*pvfGroupItemSize:]))):newBody+nb]) {
		t.Fatal("目标块之后的 body 被改动")
	}
	// 独立读回：被覆盖的那条是新内容，其它条目不变
	for i := 0; i < of; i++ {
		wantPath, wantData := pvfReadEntry(t, raw, i)
		gotPath, gotData := pvfReadEntry(t, out, i)
		if wantPath != gotPath {
			t.Fatalf("第 %d 条路径变了：%q → %q", i, wantPath, gotPath)
		}
		if i == idx {
			if !bytes.Equal(gotData, script) {
				t.Fatalf("被覆盖的条目内容不是新脚本：%x", gotData)
			}
			continue
		}
		if !bytes.Equal(wantData, gotData) {
			t.Fatalf("第 %d 条（%s）被误改", i, wantPath)
		}
	}
}

// TestReplacePVFEntryOnRealArchive：真档覆盖（默认跳过）。
// 取一条真实条目，把它**换成它自己的原内容** —— 这样判据纯粹是"结构没坏、别人没动"，
// 不引入任何语义变化。产物写到 .tmp，真档全程只读。
func TestReplacePVFEntryOnRealArchive(t *testing.T) {
	src := os.Getenv("PVF_ADDENTRY_SOURCE")
	dst := os.Getenv("PVF_ADDENTRY_OUT")
	entry := os.Getenv("PVF_REPLACE_ENTRY")
	if src == "" || dst == "" || entry == "" {
		t.Skip("未设 PVF_ADDENTRY_SOURCE / PVF_ADDENTRY_OUT / PVF_REPLACE_ENTRY")
	}
	_ = os.Remove(dst)
	v, closeSrc, err := openPVFView(src)
	if err != nil {
		t.Fatalf("openPVFView: %v", err)
	}
	idx, ok := v.pvfPathIndex()[pvfNormalizePath(entry)]
	if !ok {
		closeSrc()
		t.Fatalf("真档里没有这条：%s", entry)
	}
	rec := v.table[idx*pvfFileItemSize:]
	chunk := int(int32(binary.LittleEndian.Uint32(rec[8:12])))
	dataOff := int(int32(binary.LittleEndian.Uint32(rec[12:16])))
	dataSize := int(int32(binary.LittleEndian.Uint32(rec[16:20])))
	start, end := v.groupStart(chunk), v.groupEnd(chunk)
	closeSrc()

	in, err := os.Open(src)
	if err != nil {
		t.Fatal(err)
	}
	packed := make([]byte, end-start)
	if _, err := in.ReadAt(packed, v.bodyOff+int64(start)); err != nil {
		t.Fatal(err)
	}
	in.Close()
	pvfDecryptProtected("mAIn", packed)
	chunkData, err := pvfInflate(packed)
	if err != nil {
		t.Fatal(err)
	}
	orig := append([]byte(nil), chunkData[dataOff:dataOff+dataSize]...)
	t.Logf("目标条目 %s：idx=%d chunk=%d dataOff=%d dataSize=%d（块 %d 字节，真档 %d 条目）",
		entry, idx, chunk, dataOff, dataSize, end-start, v.fileCount)

	if err := ReplacePVFEntry(src, dst, entry, orig); err != nil {
		t.Fatalf("ReplacePVFEntry: %v", err)
	}
	in2, err := os.Stat(src)
	if err != nil {
		t.Fatal(err)
	}
	out2, err := os.Stat(dst)
	if err != nil {
		t.Fatal(err)
	}
	t.Logf("真档 %d 字节 → 产物 %d 字节（差 %+d）", in2.Size(), out2.Size(), out2.Size()-in2.Size())

	// 结构判据（按偏移读，不整档驻留）
	f, err := os.Open(dst)
	if err != nil {
		t.Fatal(err)
	}
	defer f.Close()
	h := make([]byte, pvfHeaderSize)
	if _, err := f.ReadAt(h, 0); err != nil {
		t.Fatal(err)
	}
	pvfDecryptProtected("iNfO", h)
	nf := int(int32(binary.LittleEndian.Uint32(h[24:28])))
	nb := int(int32(binary.LittleEndian.Uint32(h[32:36])))
	ng := int(int32(binary.LittleEndian.Uint32(h[36:40])))
	nh := int(int32(binary.LittleEndian.Uint32(h[40:44])))
	nn := int(int32(binary.LittleEndian.Uint32(h[44:48])))
	if nf != v.fileCount || ng != v.groupCount || nh != v.hashSize || nn != v.nameSize {
		t.Fatalf("覆盖不该改这些头字段：files %d/%d groups %d/%d hash %d/%d name %d/%d",
			v.fileCount, nf, v.groupCount, ng, v.hashSize, nh, v.nameSize, nn)
	}
	// 自洽：段边界 + bodySize 必须正好等于产物长度
	wantLen := int64(pvfHeaderSize+nf*pvfFileItemSize+nh+nn+ng*pvfGroupItemSize) + int64(nb)
	if wantLen != out2.Size() {
		t.Fatalf("段边界+bodySize=%d ≠ 产物长度 %d", wantLen, out2.Size())
	}
	t.Logf("bodySize %d → %d（delta %+d），段边界自洽 ✅", v.bodySize, nb, nb-v.bodySize)
	// 名字段整段逐字节相同（串池不变）
	od := make([]byte, v.nameSize)
	nd := make([]byte, nn)
	if _, err := f.ReadAt(nd, int64(pvfHeaderSize+nf*pvfFileItemSize+nh)); err != nil {
		t.Fatal(err)
	}
	of, err := os.Open(src)
	if err != nil {
		t.Fatal(err)
	}
	defer of.Close()
	if _, err := of.ReadAt(od, int64(pvfHeaderSize+v.fileCount*pvfFileItemSize+v.hashSize)); err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(od, nd) {
		t.Fatal("名字段（串池）被改动 —— 覆盖不该碰它")
	}
	t.Logf("名字段 %d 字节逐字节相同 ✅（串池未重压）", len(nd))
	var _ io.Reader
}
