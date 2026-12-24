package modkit

// pvfedit.go —— 内层 PVF「按路径覆盖已有条目」的**流式**实现。
//
// 与 pvfadd.go 的分工（对应业主 2026-10-07 的口径「覆盖或着织入」）：
//
//	路径**已存在** ⇒ 本文件：只换这一条，其余条目字节保留（新字节追加进它**所属的那一块**）；
//	路径**不存在** ⇒ pvfadd.go：织入一条新路径（串池 + 文件记录 + 最后一块追加）。
//
// 判定（存在与否）必须在装载时读目标 PVF 现况得出，不能靠 mod 自己声明 —— 声明会与现况漂移。
//
// # 与"织入"的关键差别
//
// 织入只动**最后一块**；覆盖要动**目标条目所属的那一块**，而且那一块后面所有组的
// 「累计末尾」都要整体平移 delta。所以 body 要分三段写：目标块之前 / 新块 / 目标块之后。
// 这三段都是纯拷贝（目标是 726 MB，不能整档驻留）。

import (
	"bytes"
	"encoding/binary"
	"fmt"
	"io"
	"os"
)

// pvfView 是编辑一份内层 PVF 所需的最小视图：头部 + 文件表 + 两个串池。
//
// 刻意**不**保留整档：真档 726 MB，文件表 129 MB、strW 解出来 471 MB（实测），
// 加上哈希流 51 MB 已经是可接受的上限；body（528 MB）一律按偏移流式拷贝。
type pvfView struct {
	header    [pvfHeaderSize]byte // 明文
	fileCount int
	bodySize  int
	groupCount int
	hashSize  int
	nameSize  int
	tableOff  int64
	hashOff   int64
	nameOff   int64
	groupOff  int64
	bodyOff   int64
	table     []byte
	groups    []byte // 已解 Gidx 保护
	strA      []byte
	strW      []byte
}

// pvfPathIndex 返回 归一化路径 → 文件表下标（同名取第一条，与服务端 parseFiles 同判据）。
func (v *pvfView) pvfPathIndex() map[string]int {
	idx := make(map[string]int, v.fileCount)
	for i := 0; i < v.fileCount; i++ {
		rec := v.table[i*pvfFileItemSize:]
		name := v.resolve(int(int32(binary.LittleEndian.Uint32(rec[0:4]))))
		dir := v.resolve(int(int32(binary.LittleEndian.Uint32(rec[4:8]))))
		p := dir
		if p != "" && name != "" {
			p += "/"
		}
		p += name
		p = pvfNormalizePath(p)
		if p == "" {
			continue
		}
		if _, ok := idx[p]; !ok {
			idx[p] = i
		}
	}
	return idx
}

func (v *pvfView) resolve(magic int) string {
	if magic < 0 {
		return ""
	}
	if magic&1 != 0 {
		return pvfReadUTF16String(v.strW, (magic>>1)*2)
	}
	return pvfReadNULString(v.strA, magic>>1)
}

func pvfReadNULString(buf []byte, start int) string {
	if start < 0 || start >= len(buf) {
		return ""
	}
	end := bytes.IndexByte(buf[start:], 0)
	if end < 0 {
		return string(buf[start:])
	}
	return string(buf[start : start+end])
}

func pvfReadUTF16String(buf []byte, start int) string {
	if start < 0 || start >= len(buf) {
		return ""
	}
	out := make([]rune, 0, 32)
	for i := start; i+1 < len(buf); i += 2 {
		u := binary.LittleEndian.Uint16(buf[i : i+2])
		if u == 0 {
			break
		}
		out = append(out, rune(u))
	}
	return string(out)
}

func pvfNormalizePath(p string) string {
	out := make([]byte, 0, len(p))
	for i := 0; i < len(p); i++ {
		c := p[i]
		if c == '\\' {
			c = '/'
		}
		if c >= 'A' && c <= 'Z' {
			c += 'a' - 'A'
		}
		out = append(out, c)
	}
	return string(out)
}

// openPVFView 只读打开内层 PVF 的"最小视图"。
func openPVFView(src string) (*pvfView, func() error, error) {
	in, err := os.Open(src)
	if err != nil {
		return nil, nil, err
	}
	closeFn := func() error { return in.Close() }
	fail := func(e error) (*pvfView, func() error, error) {
		in.Close()
		return nil, nil, e
	}
	st, err := in.Stat()
	if err != nil {
		return fail(err)
	}
	v := &pvfView{}
	if _, err := io.ReadFull(in, v.header[:]); err != nil {
		return fail(fmt.Errorf("读头部失败：%w", err))
	}
	pvfDecryptProtected("iNfO", v.header[:])
	v.fileCount = int(int32(binary.LittleEndian.Uint32(v.header[24:28])))
	v.bodySize = int(int32(binary.LittleEndian.Uint32(v.header[32:36])))
	v.groupCount = int(int32(binary.LittleEndian.Uint32(v.header[36:40])))
	v.hashSize = int(int32(binary.LittleEndian.Uint32(v.header[40:44])))
	v.nameSize = int(int32(binary.LittleEndian.Uint32(v.header[44:48])))
	if v.fileCount <= 0 || v.groupCount <= 0 || v.hashSize < 0 || v.nameSize < 0 {
		return fail(fmt.Errorf("头部长度字段非法：files=%d groups=%d hash=%d name=%d",
			v.fileCount, v.groupCount, v.hashSize, v.nameSize))
	}
	v.tableOff = pvfHeaderSize
	v.hashOff = v.tableOff + int64(v.fileCount*pvfFileItemSize)
	v.nameOff = v.hashOff + int64(v.hashSize)
	v.groupOff = v.nameOff + int64(v.nameSize)
	v.bodyOff = v.groupOff + int64(v.groupCount*pvfGroupItemSize)
	if v.bodyOff+int64(v.bodySize) != st.Size() {
		return fail(fmt.Errorf("段边界与文件长度不自洽：bodyOff=%d + bodySize=%d ≠ %d",
			v.bodyOff, v.bodySize, st.Size()))
	}
	v.table = make([]byte, v.fileCount*pvfFileItemSize)
	if _, err := in.ReadAt(v.table, v.tableOff); err != nil {
		return fail(fmt.Errorf("读文件表失败：%w", err))
	}
	names := make([]byte, v.nameSize)
	if _, err := in.ReadAt(names, v.nameOff); err != nil {
		return fail(fmt.Errorf("读名字段失败：%w", err))
	}
	if len(names) < 8 {
		return fail(fmt.Errorf("名字段过短"))
	}
	pos := 8
	if v.strA, err = pvfDecodePool(names, &pos, "stAs", 0xe7adf7ea); err != nil {
		return fail(fmt.Errorf("解 strA 失败：%w", err))
	}
	if v.strW, err = pvfDecodePool(names, &pos, "stWs", 0xb8dea7ac); err != nil {
		return fail(fmt.Errorf("解 strW 失败：%w", err))
	}
	v.groups = make([]byte, v.groupCount*pvfGroupItemSize)
	if _, err := in.ReadAt(v.groups, v.groupOff); err != nil {
		return fail(fmt.Errorf("读组表失败：%w", err))
	}
	pvfDecryptProtected("Gidx", v.groups)
	return v, closeFn, nil
}

func (v *pvfView) groupStart(i int) int {
	if i <= 0 {
		return 0
	}
	return int(int32(binary.LittleEndian.Uint32(v.groups[(i-1)*pvfGroupItemSize:])))
}

func (v *pvfView) groupEnd(i int) int {
	return int(int32(binary.LittleEndian.Uint32(v.groups[i*pvfGroupItemSize:])))
}

// ReplacePVFEntry 从 src 流式产出一份"把 entryPath 那条换成 script"的内层 PVF 到 dst。
//
// 约束与 AddPVFEntry 同口径：script 非空、5 字节对齐、≤1 MB；entryPath **必须已存在**
//（不存在请用 AddPVFEntry 织入）。dst 只新建不覆盖；失败时删除半成品。
func ReplacePVFEntry(src, dst, entryPath string, script []byte) (retErr error) {
	if len(script) == 0 || len(script)%5 != 0 || len(script) > pvfMaxScriptSize {
		return fmt.Errorf("脚本体需非空、5 字节对齐、≤1MB（got %d）", len(script))
	}
	want := pvfNormalizePath(entryPath)
	if want == "" {
		return fmt.Errorf("条目路径不能为空")
	}
	v, closeSrc, err := openPVFView(src)
	if err != nil {
		return err
	}
	defer closeSrc()
	idx, ok := v.pvfPathIndex()[want]
	if !ok {
		return fmt.Errorf("条目不存在：%s（新路径请用 AddPVFEntry 织入）", want)
	}
	st, err := os.Stat(src)
	if err != nil {
		return err
	}
	recOff := int64(idx * pvfFileItemSize)
	chunk := int(int32(binary.LittleEndian.Uint32(v.table[recOff+8 : recOff+12])))
	if chunk < 0 || chunk >= v.groupCount {
		return fmt.Errorf("条目 %s 的 chunkIndex=%d 越界", want, chunk)
	}

	// 只读**目标条目所属的那一块**：解保护 → 解压 → 追加新字节 → 重压重保护。
	in, err := os.Open(src)
	if err != nil {
		return err
	}
	defer in.Close()
	start, end := v.groupStart(chunk), v.groupEnd(chunk)
	oldPacked := make([]byte, end-start)
	if _, err := in.ReadAt(oldPacked, v.bodyOff+int64(start)); err != nil {
		return fmt.Errorf("读目标块失败：%w", err)
	}
	pvfDecryptProtected("mAIn", oldPacked)
	oldChunk, err := pvfInflate(oldPacked)
	if err != nil {
		return fmt.Errorf("解压目标块失败：%w", err)
	}
	newChunk := append(append([]byte(nil), oldChunk...), script...)
	newPacked, err := pvfDeflate(newChunk)
	if err != nil {
		return err
	}
	pvfDecryptProtected("mAIn", newPacked)
	delta := len(newPacked) - len(oldPacked)
	newBodySize := v.bodySize + delta

	// 组表：本块起的所有"累计末尾"整体平移 delta；本块 originalSize 变为新长度。
	groups := append([]byte(nil), v.groups...)
	for i := chunk; i < v.groupCount; i++ {
		cur := int(int32(binary.LittleEndian.Uint32(groups[i*pvfGroupItemSize:])))
		binary.LittleEndian.PutUint32(groups[i*pvfGroupItemSize:], uint32(int32(cur+delta)))
	}
	binary.LittleEndian.PutUint32(groups[chunk*pvfGroupItemSize+4:], uint32(int32(len(newChunk))))
	pvfDecryptProtected("Gidx", groups)

	// 文件记录：dataOffset 指向块尾（旧块长），dataSize 为新长度；其余字段不动。
	table := append([]byte(nil), v.table...)
	binary.LittleEndian.PutUint32(table[recOff+12:recOff+16], uint32(int32(len(oldChunk))))
	binary.LittleEndian.PutUint32(table[recOff+16:recOff+20], uint32(int32(len(script))))

	// 头部：只改 bodySize。
	header := append([]byte(nil), v.header[:]...)
	binary.LittleEndian.PutUint32(header[32:36], uint32(int32(newBodySize)))
	pvfDecryptProtected("iNfO", header)

	// 落盘：hdr + 文件表 + 哈希流(原样) + 名字段(原样) + 组表 + body 三段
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
	section := func(off, size int64) error {
		if size <= 0 {
			return nil
		}
		if _, err := in.Seek(off, io.SeekStart); err != nil {
			return err
		}
		_, err := io.CopyN(dstFile, in, size)
		return err
	}
	if _, err := dstFile.Write(header); err != nil {
		return err
	}
	if _, err := dstFile.Write(table); err != nil {
		return err
	}
	if err := section(v.hashOff, int64(v.hashSize)); err != nil {
		return fmt.Errorf("拷贝哈希流失败：%w", err)
	}
	if err := section(v.nameOff, int64(v.nameSize)); err != nil {
		return fmt.Errorf("拷贝名字段失败：%w", err)
	}
	if _, err := dstFile.Write(groups); err != nil {
		return err
	}
	if err := section(v.bodyOff, int64(start)); err != nil {
		return fmt.Errorf("拷贝目标块之前的 body 失败：%w", err)
	}
	if _, err := dstFile.Write(newPacked); err != nil {
		return err
	}
	if err := section(v.bodyOff+int64(end), int64(v.bodySize-end)); err != nil {
		return fmt.Errorf("拷贝目标块之后的 body 失败：%w", err)
	}
	if err := dstFile.Sync(); err != nil {
		return err
	}
	_ = st
	return dstFile.Close()
}
