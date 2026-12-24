package modkit

// pvfadd.go —— 内层 PVF「新增条目」的**流式**实现（业主 2026-10-07 第四步）。
//
// # 为什么要移植而不是 import
//
// 格式知识原本在服务端仓（`dfolan/internal/catalog/pvf`），但启动器仓是**独立模块**，
// 玩家机上不可能把服务端源码一起带着编译，所以这里按同一份规范重写一遍。
// 逐字段来源：服务端 `parse.go`（布局）、`rewrite.go`（chunk 追加机制）、
// `l10n.go`（串池编解码 + 写出骨架）、`crypto.go`（流密码）。
//
// # 为什么不整档读进内存
//
// 真档 `Script.inner.pvf` 是 726 MB / 5,650,173 条 / 82,571 组；展开态光
// `strW` 解码后就有 **471 MB**（实测），加上文件表 129 MB 与哈希流 51 MB，
// 峰值会到 GB 级。所以这里**只把必须改的段读进内存**：
//
//	header 48B / 文件名段（两个池）/ 组表（82571×8B）/ **最后一块**
//
// 文件表、哈希流、body 里最后一块**之前**的部分，全部按偏移**流式拷贝**。
//
// # 哈希流为什么原样拷贝
//
// 服务端的路径查找只建在**文件表**上（`parse.go` 的 pathIdx 由文件表逐条填），
// 哈希流只被当作偏移/长度与尺寸自洽校验的对象，**从不参与解析**。
// 详见 `docs/todo/PVF条目级mod扩展方案.md` §0.1。

import (
	"bytes"
	"compress/zlib"
	"encoding/binary"
	"fmt"
	"io"
	"os"
	"path"
	"strings"
	"unicode/utf16"
)

// 内层 PVF 的段布局常量（与服务端 parse.go 保持一致）。
const (
	pvfHeaderSize    = 0x30
	pvfFileItemSize  = 0x18
	pvfGroupItemSize = 8
	// pvfMaxScriptSize 是单个条目的体积上限。它的作用是**挡住"指错了文件"**
	// （把一个 NPK 当成脚本塞进来），不是格式限制。
	//
	// 从前是 1 MB —— 那是照物品脚本设的，结果把**清单文件**挡在门外：
	// `list/equipment.lst` 4.24 MB、`list/stackable.lst` 1.76 MB，而物品/装备的
	// 存在性正是由这两份清单决定的（第 4 版就是靠给它们各加若干行来登记新装扮）。
	// 实测撞到：`片段 list/equipment.lst 的脚本体需非空、5 字节对齐、≤1MB（got 4244560）`。
	// 抬到 64 MB：任何真实脚本都远低于它，而 MB 级清单能过。
	pvfMaxScriptSize = 64 * 1024 * 1024
)

// pvfXor 是那套对称流密码（加解同一路）：按 key 的 UTF-16 码元算种子，
// 再用 `0x343FD` 线性同余生成 4 字节一组的异或键。magic 取 0x269EC3 或 0x269EC9。
func pvfXor(key string, buf []byte, magic uint32) {
	if key == "" || len(buf) == 0 {
		return
	}
	words := utf16.Encode([]rune(key))
	if len(words) < 4 {
		return
	}
	size := len(buf)
	tail := size
	seed := uint32(0x339E9711)*uint32(words[0]) +
		0x393*(uint32(words[3])+0x393*(uint32(words[2])+0x393*uint32(words[1])))
	if size >= 4 {
		quadCount := size >> 2
		tail = size - (quadCount << 2)
		for idx := 0; idx < quadCount; idx++ {
			t1 := 0x343FD*seed + magic
			seed = 0x343FD*t1 + magic
			xorKey := (t1 & 0xFFFF0000) + (seed >> 16)
			off := idx << 2
			binary.LittleEndian.PutUint32(buf[off:off+4], binary.LittleEndian.Uint32(buf[off:off+4])^xorKey)
		}
	}
	if tail > 0 {
		t1 := 0x343FD*seed + magic
		t2 := 0x343FD*t1 + magic
		finalKey := (t1 & 0xFFFF0000) + (t2 >> 16)
		var keyBytes [4]byte
		binary.LittleEndian.PutUint32(keyBytes[:], finalKey)
		start := size - tail
		for idx := 0; idx < tail; idx++ {
			buf[start+idx] ^= keyBytes[idx]
		}
	}
}

// 四个受保护节段各自用的 key 与 magic（与服务端同名同值）。
func pvfDecryptProtected(key string, buf []byte) { pvfXor(key, buf, 0x269EC3) }
func pvfDecryptPString(key string, buf []byte)   { pvfXor(key, buf, 0x269EC9) }

// pvfDecodePool 解出一个串池帧：`[u32 len(enc)^xor][u32 len(plain)^len(enc)][enc]`。
func pvfDecodePool(names []byte, pos *int, key string, xorConst uint32) ([]byte, error) {
	if *pos+8 > len(names) {
		return nil, fmt.Errorf("串池帧头越界")
	}
	encSize := int(binary.LittleEndian.Uint32(names[*pos:*pos+4]) ^ xorConst)
	wantPlain := binary.LittleEndian.Uint32(names[*pos+4 : *pos+8])
	*pos += 8
	if encSize <= 0 || *pos+encSize > len(names) {
		return nil, fmt.Errorf("串池帧长度非法：%d", encSize)
	}
	enc := append([]byte(nil), names[*pos:*pos+encSize]...)
	*pos += encSize
	pvfDecryptPString(key, enc)
	out, err := pvfInflate(enc)
	if err != nil {
		return nil, err
	}
	if want := int(wantPlain ^ uint32(encSize)); want != len(out) {
		return nil, fmt.Errorf("串池解出长度不符：want %d got %d", want, len(out))
	}
	return out, nil
}

// pvfEncodePool 与 pvfDecodePool 对称。
func pvfEncodePool(plain []byte, key string, xorConst uint32) ([]byte, error) {
	var buf bytes.Buffer
	zw := zlib.NewWriter(&buf)
	if _, err := zw.Write(plain); err != nil {
		return nil, err
	}
	if err := zw.Close(); err != nil {
		return nil, err
	}
	enc := buf.Bytes()
	pvfDecryptPString(key, enc)
	out := make([]byte, 0, 8+len(enc))
	var head [8]byte
	binary.LittleEndian.PutUint32(head[0:4], uint32(len(enc))^xorConst)
	binary.LittleEndian.PutUint32(head[4:8], uint32(len(plain))^uint32(len(enc)))
	out = append(out, head[:]...)
	return append(out, enc...), nil
}

// pvfAppendString 按"魔法偏移"约定把一个串追加进窄池或宽池，返回 magic。
// 约定：magic&1==1 ⇒ 宽池，字节偏移 (magic>>1)*2；magic&1==0 ⇒ 窄池，偏移 magic>>1。串 NUL 结尾。
func pvfAppendString(strA, strW *[]byte, s string) (magic int) {
	if s == "" {
		return 0
	}
	if pvfIsASCII(s) {
		off := len(*strA)
		*strA = append(*strA, []byte(s)...)
		*strA = append(*strA, 0)
		return off << 1
	}
	return pvfAppendWideString(strW, s)
}

// pvfAppendWideString keeps script references in persistent native UTF-16 storage.
// Directory and filename records can continue using pvfAppendString.
func pvfAppendWideString(strW *[]byte, s string) int {
	if s == "" {
		return 0
	}
	off := len(*strW)
	for _, u := range utf16.Encode([]rune(s)) {
		*strW = append(*strW, byte(u), byte(u>>8))
	}
	*strW = append(*strW, 0, 0)
	return (off>>1)<<1 | 1
}

func pvfIsASCII(s string) bool {
	for i := 0; i < len(s); i++ {
		if s[i] >= 0x80 {
			return false
		}
	}
	return true
}

func pvfInflate(data []byte) ([]byte, error) {
	r, err := zlib.NewReader(bytes.NewReader(data))
	if err != nil {
		return nil, err
	}
	defer r.Close()
	return io.ReadAll(r)
}

func pvfDeflate(plain []byte) ([]byte, error) {
	var buf bytes.Buffer
	zw, err := zlib.NewWriterLevel(&buf, zlib.BestCompression)
	if err != nil {
		return nil, err
	}
	if _, err := zw.Write(plain); err != nil {
		return nil, err
	}
	if err := zw.Close(); err != nil {
		return nil, err
	}
	return buf.Bytes(), nil
}

// AddPVFEntry 从 src 流式产出一份"多了一条新脚本"的内层 PVF 到 dst。
//
// 约束（与服务端 WriteEntryAdded 同口径）：
//   - entryPath 必须是**当前档里不存在**的路径；
//   - script 非空、长度是 5 的倍数（PVF 单元 = type + u32）、≤1 MB；
//   - 目标 chunk 取**最后一块**（与服务端同策略：只重压它，前面各块字节整段照抄）；
//   - 哈希流**逐字节原样**（服务端解析不读它）。
//
// dst 只新建、不覆盖（O_CREATE|O_EXCL）；失败时由调用方删除半成品。
func AddPVFEntry(src, dst, entryPath string, script []byte) (retErr error) {
	entryPath = strings.Trim(strings.ReplaceAll(entryPath, "\\", "/"), "/")
	if entryPath == "" {
		return fmt.Errorf("条目路径不能为空")
	}
	if len(script) == 0 || len(script)%5 != 0 || len(script) > pvfMaxScriptSize {
		return fmt.Errorf("脚本体需非空、5 字节对齐、≤1MB（got %d）", len(script))
	}
	in, err := os.Open(src)
	if err != nil {
		return err
	}
	defer in.Close()
	st, err := in.Stat()
	if err != nil {
		return err
	}

	// ---- 1) 头部：解保护，读出各段长度 ----
	rawHeader := make([]byte, pvfHeaderSize)
	if _, err := io.ReadFull(in, rawHeader); err != nil {
		return fmt.Errorf("读头部失败：%w", err)
	}
	plainHeader := append([]byte(nil), rawHeader...)
	pvfDecryptProtected("iNfO", plainHeader)
	fileCount := int(int32(binary.LittleEndian.Uint32(plainHeader[24:28])))
	bodySize := int(int32(binary.LittleEndian.Uint32(plainHeader[32:36])))
	groupCount := int(int32(binary.LittleEndian.Uint32(plainHeader[36:40])))
	hashSize := int(int32(binary.LittleEndian.Uint32(plainHeader[40:44])))
	nameSize := int(int32(binary.LittleEndian.Uint32(plainHeader[44:48])))
	if fileCount <= 0 || groupCount <= 0 || hashSize < 0 || nameSize < 0 {
		return fmt.Errorf("头部长度字段非法：files=%d groups=%d hash=%d name=%d", fileCount, groupCount, hashSize, nameSize)
	}
	tableSize := fileCount * pvfFileItemSize
	hashOff := int64(pvfHeaderSize + tableSize)
	nameOff := hashOff + int64(hashSize)
	groupOff := nameOff + int64(nameSize)
	bodyOff := groupOff + int64(groupCount*pvfGroupItemSize)
	if bodyOff+int64(bodySize) != st.Size() {
		return fmt.Errorf("段边界与文件长度不自洽：bodyOff=%d + bodySize=%d ≠ %d", bodyOff, bodySize, st.Size())
	}

	// ---- 2) 串池：整段读进来（必须重压，无法流式） ----
	nameSection := make([]byte, nameSize)
	if _, err := in.ReadAt(nameSection, nameOff); err != nil {
		return fmt.Errorf("读名字段失败：%w", err)
	}
	if len(nameSection) < 8 {
		return fmt.Errorf("名字段过短")
	}
	pos := 8
	strA, err := pvfDecodePool(nameSection, &pos, "stAs", 0xe7adf7ea)
	if err != nil {
		return fmt.Errorf("解 strA 失败：%w", err)
	}
	strW, err := pvfDecodePool(nameSection, &pos, "stWs", 0xb8dea7ac)
	if err != nil {
		return fmt.Errorf("解 strW 失败：%w", err)
	}
	dir, name := path.Split(entryPath)
	dir = strings.TrimSuffix(dir, "/")
	beforeA, beforeW := len(strA), len(strW)
	dirMagic := pvfAppendString(&strA, &strW, dir)
	nameMagic := pvfAppendString(&strA, &strW, name)
	encA, err := pvfEncodePool(strA, "stAs", 0xe7adf7ea)
	if err != nil {
		return err
	}
	encW, err := pvfEncodePool(strW, "stWs", 0xb8dea7ac)
	if err != nil {
		return err
	}
	newNameSection := append([]byte(nil), nameSection[:8]...)
	newNameSection = append(newNameSection, encA...)
	newNameSection = append(newNameSection, encW...)
	_ = beforeA
	_ = beforeW

	// ---- 3) 组表：整段读进来，只改最后一条 ----
	groupBytes := make([]byte, groupCount*pvfGroupItemSize)
	if _, err := in.ReadAt(groupBytes, groupOff); err != nil {
		return fmt.Errorf("读组表失败：%w", err)
	}
	pvfDecryptProtected("Gidx", groupBytes)
	last := groupCount - 1
	startOfLast := 0
	if last > 0 {
		startOfLast = int(int32(binary.LittleEndian.Uint32(groupBytes[(last-1)*pvfGroupItemSize:])))
	}
	lastEnd := int(int32(binary.LittleEndian.Uint32(groupBytes[last*pvfGroupItemSize:])))
	lastOrig := int(int32(binary.LittleEndian.Uint32(groupBytes[last*pvfGroupItemSize+4:])))
	if lastEnd != bodySize || startOfLast < 0 || startOfLast > bodySize {
		return fmt.Errorf("最后一组与 bodySize 不自洽：start=%d end=%d bodySize=%d", startOfLast, lastEnd, bodySize)
	}

	// ---- 4) 只读最后一块：解保护 → 解压 → 追加密本体 → 重压重保护 ----
	oldPacked := make([]byte, bodySize-startOfLast)
	if _, err := in.ReadAt(oldPacked, bodyOff+int64(startOfLast)); err != nil {
		return fmt.Errorf("读最后一块失败：%w", err)
	}
	pvfDecryptProtected("mAIn", oldPacked)
	oldChunk, err := pvfInflate(oldPacked)
	if err != nil {
		return fmt.Errorf("解压最后一块失败：%w", err)
	}
	if len(oldChunk) != lastOrig {
		return fmt.Errorf("最后一块解出长度不符：want %d got %d", lastOrig, len(oldChunk))
	}
	newChunk := append(append([]byte(nil), oldChunk...), script...)
	newPacked, err := pvfDeflate(newChunk)
	if err != nil {
		return err
	}
	pvfDecryptProtected("mAIn", newPacked)
	newBodySize := bodySize - len(oldPacked) + len(newPacked)
	delta := newBodySize - bodySize
	binary.LittleEndian.PutUint32(groupBytes[last*pvfGroupItemSize:], uint32(int32(lastEnd+delta)))
	binary.LittleEndian.PutUint32(groupBytes[last*pvfGroupItemSize+4:], uint32(int32(len(newChunk))))
	pvfDecryptProtected("Gidx", groupBytes)

	// ---- 5) 新文件记录 ----
	rec := make([]byte, pvfFileItemSize)
	for i, v := range []int{nameMagic, dirMagic, last, len(oldChunk), len(script), 1} {
		binary.LittleEndian.PutUint32(rec[i*4:], uint32(int32(v)))
	}

	// ---- 6) 头部：fileCount+1 / bodySize / nameSize ----
	binary.LittleEndian.PutUint32(plainHeader[24:28], uint32(int32(fileCount+1)))
	binary.LittleEndian.PutUint32(plainHeader[32:36], uint32(int32(newBodySize)))
	binary.LittleEndian.PutUint32(plainHeader[44:48], uint32(int32(len(newNameSection))))
	outHeader := append([]byte(nil), plainHeader...)
	pvfDecryptProtected("iNfO", outHeader)

	// ---- 7) 落盘：hdr + 文件表(+新记录) + 哈希流(原样) + 名字段 + 组表 + body ----
	dstFile, err := os.OpenFile(dst, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o600)
	if err != nil {
		return err
	}
	defer func() {
		if retErr != nil {
			dstFile.Close()
			os.Remove(dst)
		}
	}()
	w := func(b []byte) error {
		_, err := dstFile.Write(b)
		return err
	}
	// 文件表：从源档流式拷贝（不整段驻留 —— 真档 129 MB）
	section := func(off, size int64) error {
		if _, err := in.Seek(off, io.SeekStart); err != nil {
			return err
		}
		_, err := io.CopyN(dstFile, in, size)
		return err
	}
	if err := w(outHeader); err != nil {
		return err
	}
	if err := section(pvfHeaderSize, int64(tableSize)); err != nil {
		return fmt.Errorf("拷贝文件表失败：%w", err)
	}
	if err := w(rec); err != nil {
		return err
	}
	if err := section(hashOff, int64(hashSize)); err != nil {
		return fmt.Errorf("拷贝哈希流失败：%w", err)
	}
	if err := w(newNameSection); err != nil {
		return err
	}
	if err := w(groupBytes); err != nil {
		return err
	}
	if err := section(bodyOff, int64(startOfLast)); err != nil {
		return fmt.Errorf("拷贝 body 前缀失败：%w", err)
	}
	if err := w(newPacked); err != nil {
		return err
	}
	if err := dstFile.Sync(); err != nil {
		return err
	}
	return dstFile.Close()
}
