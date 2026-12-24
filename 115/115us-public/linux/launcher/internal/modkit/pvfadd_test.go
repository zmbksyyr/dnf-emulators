package modkit

// pvfadd_test.go —— 内层 PVF 新增条目的往返验证。
//
// 两级：
//  1. 合成归档（两个 chunk）——每次 go test 都跑，含"只有最后一块被重压"的字节判据；
//  2. 真档（环境变量开启）——`PVF_ADDENTRY_SOURCE` / `PVF_ADDENTRY_OUT`。

import (
	"bytes"
	"encoding/binary"
	"os"
	"path/filepath"
	"testing"
)

// pvfFixture 造一份**两个 chunk** 的内层 PVF 合成档，返回路径。
//
// 为什么是两个 chunk：只有一个块时 `startOfLast == 0`、body 前缀为空 ——
// "拷贝前面各块 + 只重压最后一块"那条路走不到，而那正是真档（82,571 组）走的路。
func pvfFixture(t *testing.T) string {
	t.Helper()
	pool := []byte{0}
	add := func(s string) int {
		off := len(pool) * 2
		pool = append(pool, []byte(s)...)
		pool = append(pool, 0)
		return off
	}
	dir := add("Dir")
	n0 := add("a.stk")
	n1 := add("b.stk")

	chunk0 := bytes.Repeat([]byte{0x11}, 12)
	chunk1 := bytes.Repeat([]byte{0x22}, 8)
	pack := func(b []byte) []byte {
		p, err := pvfDeflate(b)
		if err != nil {
			t.Fatal(err)
		}
		pvfDecryptProtected("mAIn", p)
		return p
	}
	p0, p1 := pack(chunk0), pack(chunk1)

	encA, err := pvfEncodePool(pool, "stAs", 0xe7adf7ea)
	if err != nil {
		t.Fatal(err)
	}
	encW, err := pvfEncodePool([]byte{0, 0}, "stWs", 0xb8dea7ac)
	if err != nil {
		t.Fatal(err)
	}
	names := append(make([]byte, 8), encA...)
	names = append(names, encW...)

	hashes := make([]byte, 8)
	pvfDecryptProtected("HSrm", hashes)

	groups := make([]byte, 2*pvfGroupItemSize)
	binary.LittleEndian.PutUint32(groups[0:], uint32(len(p0)))
	binary.LittleEndian.PutUint32(groups[4:], uint32(len(chunk0)))
	binary.LittleEndian.PutUint32(groups[8:], uint32(len(p0)+len(p1)))
	binary.LittleEndian.PutUint32(groups[12:], uint32(len(chunk1)))
	pvfDecryptProtected("Gidx", groups)

	rows := []struct{ name, chunk, off, size int }{{n0, 0, 0, 6}, {n1, 1, 0, 8}}
	table := make([]byte, len(rows)*pvfFileItemSize)
	for i, r := range rows {
		p := table[i*pvfFileItemSize:]
		for j, v := range []int{r.name, dir, r.chunk, r.off, r.size, 1} {
			binary.LittleEndian.PutUint32(p[j*4:], uint32(int32(v)))
		}
	}

	header := make([]byte, pvfHeaderSize)
	binary.LittleEndian.PutUint32(header, 0x6E6B7069) // "nkpi"
	for off, v := range map[int]int{24: len(rows), 32: len(p0) + len(p1), 36: 2, 40: len(hashes), 44: len(names)} {
		binary.LittleEndian.PutUint32(header[off:], uint32(v))
	}
	pvfDecryptProtected("iNfO", header)

	raw := append(header, table...)
	raw = append(raw, hashes...)
	raw = append(raw, names...)
	raw = append(raw, groups...)
	raw = append(raw, p0...)
	raw = append(raw, p1...)

	p := filepath.Join(t.TempDir(), "fixture.pvf")
	if err := os.WriteFile(p, raw, 0o600); err != nil {
		t.Fatal(err)
	}
	return p
}

// pvfReadEntry 用**独立的**读法把某条记录的内容读出来（只依赖解码器，不碰写入器的内部状态）。
func pvfReadEntry(t *testing.T, raw []byte, index int) (string, []byte) {
	t.Helper()
	hdr := append([]byte(nil), raw[:pvfHeaderSize]...)
	pvfDecryptProtected("iNfO", hdr)
	fileCount := int(int32(binary.LittleEndian.Uint32(hdr[24:28])))
	groupCount := int(int32(binary.LittleEndian.Uint32(hdr[36:40])))
	hashSize := int(int32(binary.LittleEndian.Uint32(hdr[40:44])))
	nameSize := int(int32(binary.LittleEndian.Uint32(hdr[44:48])))
	if index >= fileCount {
		t.Fatalf("索引越界：%d ≥ %d", index, fileCount)
	}
	tableOff := pvfHeaderSize
	rec := raw[tableOff+index*pvfFileItemSize:]
	nameMagic := int(int32(binary.LittleEndian.Uint32(rec[0:4])))
	pathMagic := int(int32(binary.LittleEndian.Uint32(rec[4:8])))
	chunk := int(int32(binary.LittleEndian.Uint32(rec[8:12])))
	dataOff := int(int32(binary.LittleEndian.Uint32(rec[12:16])))
	dataSize := int(int32(binary.LittleEndian.Uint32(rec[16:20])))

	nameOff := tableOff + fileCount*pvfFileItemSize + hashSize
	names := raw[nameOff : nameOff+nameSize]
	pos := 8
	strA, err := pvfDecodePool(names, &pos, "stAs", 0xe7adf7ea)
	if err != nil {
		t.Fatal(err)
	}
	strW, err := pvfDecodePool(names, &pos, "stWs", 0xb8dea7ac)
	if err != nil {
		t.Fatal(err)
	}
	resolve := func(magic int) string {
		if magic&1 != 0 {
			return pvfReadUTF16(strW, (magic>>1)*2)
		}
		return pvfReadNul(strA, magic>>1)
	}
	entryPath := resolve(pathMagic) + "/" + resolve(nameMagic)

	groupOff := nameOff + nameSize
	groups := append([]byte(nil), raw[groupOff:groupOff+groupCount*pvfGroupItemSize]...)
	pvfDecryptProtected("Gidx", groups)
	start, end := 0, int(int32(binary.LittleEndian.Uint32(groups[chunk*pvfGroupItemSize:])))
	if chunk > 0 {
		start = int(int32(binary.LittleEndian.Uint32(groups[(chunk-1)*pvfGroupItemSize:])))
	}
	bodyOff := groupOff + groupCount*pvfGroupItemSize
	packed := append([]byte(nil), raw[bodyOff+start:bodyOff+end]...)
	pvfDecryptProtected("mAIn", packed)
	chunkData, err := pvfInflate(packed)
	if err != nil {
		t.Fatal(err)
	}
	return entryPath, chunkData[dataOff : dataOff+dataSize]
}

func pvfReadNul(buf []byte, start int) string {
	end := bytes.IndexByte(buf[start:], 0)
	if end < 0 {
		return string(buf[start:])
	}
	return string(buf[start : start+end])
}

func pvfReadUTF16(buf []byte, start int) string {
	var out []rune
	for i := start; i+1 < len(buf); i += 2 {
		u := binary.LittleEndian.Uint16(buf[i : i+2])
		if u == 0 {
			break
		}
		out = append(out, rune(u))
	}
	return string(out)
}

// TestAddPVFEntrySyntheticRoundTrip：合成档上新增一条，判据是**字节级不变量** + 独立读回。
func TestAddPVFEntrySyntheticRoundTrip(t *testing.T) {
	src := pvfFixture(t)
	raw, err := os.ReadFile(src)
	if err != nil {
		t.Fatal(err)
	}
	script := []byte{3, 0, 0, 0, 0, 0, 0, 0, 0, 0} // 10 字节 = 2 个 PVF 单元
	dst := filepath.Join(t.TempDir(), "added.pvf")
	if err := AddPVFEntry(src, dst, "Dir/c.stk", script); err != nil {
		t.Fatalf("AddPVFEntry: %v", err)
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
	of, _, og, oh, on := hdr(raw)
	nf, nb, ng, nh, nn := hdr(out)
	if nf != of+1 || ng != og || nh != oh {
		t.Fatalf("头字段不对：files %d→%d groups %d→%d hash %d→%d", of, nf, og, ng, oh, nh)
	}
	// 文件表前缀逐字节
	if !bytes.Equal(raw[pvfHeaderSize:pvfHeaderSize+of*pvfFileItemSize],
		out[pvfHeaderSize:pvfHeaderSize+of*pvfFileItemSize]) {
		t.Fatal("文件表前缀被改动")
	}
	// 哈希流逐字节
	oldHash := pvfHeaderSize + of*pvfFileItemSize
	newHash := pvfHeaderSize + nf*pvfFileItemSize
	if !bytes.Equal(raw[oldHash:oldHash+oh], out[newHash:newHash+oh]) {
		t.Fatal("哈希流被改动")
	}
	// 组表：除最后一条外逐字节
	oldGroup := oldHash + oh + on
	newGroup := newHash + nh + nn
	ogb := raw[oldGroup : oldGroup+og*pvfGroupItemSize]
	ngb := out[newGroup : newGroup+ng*pvfGroupItemSize]
	if !bytes.Equal(ogb[:len(ogb)-pvfGroupItemSize], ngb[:len(ngb)-pvfGroupItemSize]) {
		t.Fatal("组表里除最后一条外的记录被改动")
	}
	// 组表字段（读之前必须解 Gidx 保护）
	ogp := append([]byte(nil), ogb...)
	pvfDecryptProtected("Gidx", ogp)
	ngp := append([]byte(nil), ngb...)
	pvfDecryptProtected("Gidx", ngp)
	li := (og - 1) * pvfGroupItemSize
	if got := int(int32(binary.LittleEndian.Uint32(ngp[li+4:]))); got != int(int32(binary.LittleEndian.Uint32(ogp[li+4:])))+len(script) {
		t.Fatalf("最后一块 originalSize 没按新增长度长大：%d", got)
	}
	if got := int(int32(binary.LittleEndian.Uint32(ngp[li:]))); got != nb {
		t.Fatalf("最后一块累计末尾 %d ≠ bodySize %d", got, nb)
	}
	// body：最后一块之前逐字节
	oldBody := oldGroup + og*pvfGroupItemSize
	newBody := newGroup + ng*pvfGroupItemSize
	prefix := 0
	if og > 1 {
		prefix = int(int32(binary.LittleEndian.Uint32(ogp[(og-2)*pvfGroupItemSize:])))
	}
	if !bytes.Equal(raw[oldBody:oldBody+prefix], out[newBody:newBody+prefix]) {
		t.Fatal("body 在最后一块之前的整段被改动")
	}
	if nb != len(out)-newBody {
		t.Fatalf("bodySize 与产物长度不自洽：%d vs %d", nb, len(out)-newBody)
	}
	// 独立读回：既有两条 + 新条目
	for i := 0; i < of; i++ {
		wantPath, wantData := pvfReadEntry(t, raw, i)
		gotPath, gotData := pvfReadEntry(t, out, i)
		if wantPath != gotPath || !bytes.Equal(wantData, gotData) {
			t.Fatalf("既有条目 %d（%s）被改动", i, wantPath)
		}
	}
	gotPath, gotData := pvfReadEntry(t, out, nf-1)
	if gotPath != "Dir/c.stk" {
		t.Fatalf("新条目路径解出 = %q，期望 Dir/c.stk", gotPath)
	}
	if !bytes.Equal(gotData, script) {
		t.Fatalf("新条目内容不一致：%x ≠ %x", gotData, script)
	}
}

func TestAddPVFEntryRefusals(t *testing.T) {
	src := pvfFixture(t)
	dst := filepath.Join(t.TempDir(), "x.pvf")
	if err := AddPVFEntry(src, dst, "Dir/bad.stk", make([]byte, 7)); err == nil {
		t.Fatal("非 5 字节对齐必须被拒绝")
	}
	if err := AddPVFEntry(src, dst, "Dir/empty.stk", nil); err == nil {
		t.Fatal("空脚本体必须被拒绝")
	}
	if err := AddPVFEntry(src, dst, "Dir/big.stk", make([]byte, pvfMaxScriptSize+5)); err == nil {
		t.Fatal("超过 1MB 必须被拒绝")
	}
	if _, err := os.Stat(dst); err == nil {
		t.Fatal("被拒绝的调用不该留下输出文件")
	}
}

// TestAddPVFEntryOnRealArchive：真档验证（默认跳过）。
func TestAddPVFEntryOnRealArchive(t *testing.T) {
	src := os.Getenv("PVF_ADDENTRY_SOURCE")
	dst := os.Getenv("PVF_ADDENTRY_OUT")
	if src == "" || dst == "" {
		t.Skip("未设 PVF_ADDENTRY_SOURCE / PVF_ADDENTRY_OUT")
	}
	script := []byte{3, 0, 0, 0, 0, 0, 0, 0, 0, 0}
	if err := AddPVFEntry(src, dst, "pvfmod/selfcheck/probe.txt", script); err != nil {
		t.Fatalf("AddPVFEntry: %v", err)
	}
	in, err := os.Stat(src)
	if err != nil {
		t.Fatal(err)
	}
	out, err := os.Stat(dst)
	if err != nil {
		t.Fatal(err)
	}
	t.Logf("真档 %d 字节 → 产物 %d 字节（差 %+d）", in.Size(), out.Size(), out.Size()-in.Size())

	raw, err := os.ReadFile(dst)
	if err != nil {
		t.Fatal(err)
	}
	hdr := append([]byte(nil), raw[:pvfHeaderSize]...)
	pvfDecryptProtected("iNfO", hdr)
	fileCount := int(int32(binary.LittleEndian.Uint32(hdr[24:28])))
	groupCount := int(int32(binary.LittleEndian.Uint32(hdr[36:40])))
	hashSize := int(int32(binary.LittleEndian.Uint32(hdr[40:44])))
	nameSize := int(int32(binary.LittleEndian.Uint32(hdr[44:48])))
	if fileCount != 5650174 {
		t.Fatalf("条目数 = %d，期望 5650174（5650173+1）", fileCount)
	}
	if groupCount != 82571 {
		t.Fatalf("组数 = %d，期望 82571", groupCount)
	}
	if hashSize != 53780164 {
		t.Fatalf("哈希流长度 = %d，期望 53780164（原样）", hashSize)
	}
	// 新记录必须是最后一条
	tableBase := pvfHeaderSize + (fileCount-1)*pvfFileItemSize
	if got := int(int32(binary.LittleEndian.Uint32(raw[tableBase+16 : tableBase+20]))); got != len(script) {
		t.Fatalf("新记录 dataSize = %d，期望 %d", got, len(script))
	}
	if got := int(int32(binary.LittleEndian.Uint32(raw[tableBase+20 : tableBase+24]))); got != 1 {
		t.Fatalf("新记录 dataType = %d，期望 1", got)
	}
	gotPath, gotData := pvfReadEntry(t, raw, fileCount-1)
	if gotPath != "pvfmod/selfcheck/probe.txt" {
		t.Fatalf("新条目路径解出 = %q", gotPath)
	}
	if !bytes.Equal(gotData, script) {
		t.Fatalf("新条目内容不一致：%x", gotData)
	}
	t.Logf("新条目读回 %d 字节，路径 %s ✅（nameSize=%d）", len(gotData), gotPath, nameSize)
}
