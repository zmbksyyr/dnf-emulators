package modkit

// pvfapply.go —— **单趟**把多个 pvf 片段落进一份新的内层 PVF。
//
// # 为什么必须单趟
//
// 逐片段套用等于把 726 MB 重写 N 次（实测单次覆盖 12 秒、单次织入 9 秒）。
// 一个装 30 个片段的 mod 就是 5 分钟以上，而且每次都读一遍 129 MB 文件表 + 471 MB 串池。
// 所以这里一次装载、一次重建、一次写出：
//
//	装载  头部 + 文件表 + 两个串池 + 组表（都要动）
//	逐片段 已存在 ⇒ 追加进**它所属的那一块**；不存在 ⇒ 追加进**最后一块** + 新记录 + 新串
//	重建  组表（累计末尾）/ 串池（仅当有织入）/ 文件表（仅当有织入）/ 头部
//	写出  头部 + 文件表 + 哈希流(原样) + 名字段 + 组表 + body（未动块整段拷、动过的块写新压缩）
//
// 片段进来的已经是**编码好的 5 字节单元**；"片段文件 → 单元"的编码取决于方案 §9.4 的裁决，
// 不在本文件里猜。

import (
	"encoding/binary"
	"fmt"
	"io"
	"os"
	"sort"
	"strings"
)

// PVFPoolFixup 让**覆盖**也能引用"本归档串池里还没有的字符串"。
//
// 为什么需要它（实测踩到）：单元里的字符串是一个 magic，而 magic 是**该归档自己串池里的
// 直接偏移**（decode.go：`v&1` 选池、`v>>1` 是偏移）。所以"从别的归档抄来的字符串单元"
// 在本归档里会越界 —— 客户端/GM 侧的解析器报
// `invalid source index at cell 848432`（正是追加的第一个单元）。
// **光把字节抄过来是不够的**：magic 必须换成**本归档**串池里的。
//
// 每一项的含义：Cells 里有一个字符串单元，它的 u32 字段位于字节下标 Offset 处
// （= 单元起点 + 1）；写入时把这个 u32 换成"把 Text 追加进本次串池后得到的新 magic"。
type PVFPoolFixup struct {
	Offset int
	Text   string
}

// PVFEdit 是一个待落位的片段。
type PVFEdit struct {
	// Path 是 PVF 里的路径（调用方给，内部会按正斜杠/小写归一）。
	Path string
	// DataType defaults to 1 (script cells). Type 3 retains a UTF-16 text body,
	// used by localization tables. Existing entries cannot change their type.
	DataType int
	// Cells is the encoded body, at most 64 MB. Empty .ani.als sidecars
	// represent animations without additional layers and remain empty.
	Cells []byte
	// PoolFixups 见 PVFPoolFixup。为空表示这条片段的字符串单元已经指向本归档的串池
	//（常见的物品脚本就是这种）；非空表示它是"从别的归档抄来的、必须回填 magic"的条目。
	PoolFixups []PVFPoolFixup
}

// PVFEditResult 是落位结果。
type PVFEditResult struct {
	Covered int // 覆盖了几条（目标里本来就有）
	Woven   int // 织入了几条（新增）
	// TouchedChunks 是实际被重压的块数 —— 覆盖分散在不同块时会大于 1。
	TouchedChunks int
}

// ApplyPVFEdits 单趟把 edits 落进 src 的新副本 dst。
//
// 同一个路径在一次调用里出现两次是**错误**（后一条会盖掉前一条，属于作者写错了）。
// 同一块里有多个片段是正常的：它们按 Path 升序**依次追加**，dataOffset 逐个累加。
// dst 只新建不覆盖；失败时删除半成品。
func ApplyPVFEdits(src, dst string, edits []PVFEdit) (res PVFEditResult, retErr error) {
	if len(edits) == 0 {
		return res, fmt.Errorf("没有片段可落位")
	}
	// 归一 + 查重 + 校验
	seen := make(map[string]bool, len(edits))
	norm := make([]PVFEdit, len(edits))
	for i, e := range edits {
		p := pvfNormalizePath(strings.Trim(strings.ReplaceAll(e.Path, "\\", "/"), "/"))
		if p == "" {
			return res, fmt.Errorf("第 %d 个片段路径为空", i+1)
		}
		if seen[p] {
			return res, fmt.Errorf("同一次调用里出现重复路径：%s", p)
		}
		seen[p] = true
		dataType := e.DataType
		if dataType == 0 {
			dataType = 1
		}
		if dataType != 1 && dataType != 3 {
			return res, fmt.Errorf("片段 %s 不支持数据类型 %d", p, dataType)
		}
		if len(e.Cells) > pvfMaxScriptSize {
			return res, fmt.Errorf("片段 %s 超过64MB", p)
		}
		if dataType == 1 && (len(e.Cells)%5 != 0 || (len(e.Cells) == 0 && !strings.HasSuffix(p, ".ani.als"))) {
			return res, fmt.Errorf("片段 %s 需要5字节单元；仅.ani.als可为空", p)
		}
		if dataType == 3 && (len(e.Cells) == 0 || len(e.Cells)%2 != 0 || len(e.PoolFixups) != 0) {
			return res, fmt.Errorf("片段 %s 需要非空UTF-16文本体且不能携带单元修正", p)
		}
		for _, fx := range e.PoolFixups {
			if fx.Offset < 1 || fx.Offset+4 > len(e.Cells) {
				return res, fmt.Errorf("片段 %s 的串池修正项越界：Offset=%d（脚本体只有 %d 字节）",
					p, fx.Offset, len(e.Cells))
			}
			if fx.Text == "" {
				return res, fmt.Errorf("片段 %s 的串池修正项文本为空（Offset=%d）", p, fx.Offset)
			}
		}
		norm[i] = PVFEdit{Path: p, DataType: dataType, Cells: e.Cells, PoolFixups: e.PoolFixups}
	}
	// 稳定顺序：同一块内的追加次序要可复现
	sort.Slice(norm, func(i, j int) bool { return norm[i].Path < norm[j].Path })

	v, closeSrc, err := openPVFView(src)
	if err != nil {
		return res, err
	}
	defer closeSrc()
	st, err := os.Stat(src)
	if err != nil {
		return res, err
	}

	// ---- 一次扫描：把每个片段对应到"已存在的记录下标"或标记为织入 ----
	recordOf := make([]int, len(norm))
	for i := range recordOf {
		recordOf[i] = -1
	}
	pending := make(map[string]int, len(norm))
	for i, e := range norm {
		pending[e.Path] = i
	}
	for i := 0; i < v.fileCount && len(pending) > 0; i++ {
		rec := v.table[i*pvfFileItemSize:]
		name := v.resolve(int(int32(binary.LittleEndian.Uint32(rec[0:4]))))
		dir := v.resolve(int(int32(binary.LittleEndian.Uint32(rec[4:8]))))
		p := dir
		if p != "" && name != "" {
			p += "/"
		}
		p = pvfNormalizePath(p + name)
		if p == "" {
			continue
		}
		if idx, ok := pending[p]; ok {
			recordOf[idx] = i
			delete(pending, p)
		}
	}

	// ---- 串池：织入要让池长出来；**带串池修正项的覆盖也要** ----
	strA := append([]byte(nil), v.strA...)
	strW := append([]byte(nil), v.strW...)
	needPool := false
	for i := range norm {
		if recordOf[i] < 0 || len(norm[i].PoolFixups) > 0 {
			needPool = true
			break
		}
	}
	// 应用串池修正项：把字符串追加进本次串池，并把单元里的 magic 换成新值。
	// 必须在这里做（而不是落位时逐条做），因为 magic 依赖池在本次写入里的布局。
	// 注意拷一份再改：不能就地改调用方传进来的切片。
	for i := range norm {
		if len(norm[i].PoolFixups) == 0 {
			continue
		}
		cells := append([]byte(nil), norm[i].Cells...)
		for _, fx := range norm[i].PoolFixups {
			// Native script readers may retain the resolved wchar_t pointer.
			// Narrow strings resolve through ten rotating TLS conversion buffers;
			// only the wide pool provides archive-lifetime storage for those readers.
			magic := pvfAppendWideString(&strW, fx.Text)
			binary.LittleEndian.PutUint32(cells[fx.Offset:fx.Offset+4], uint32(int32(magic)))
		}
		norm[i].Cells = cells
	}

	// ---- 逐片段：算出要动哪些块、往每块追加什么 ----
	type chunkPlan struct {
		data     []byte // 原块数据 + 已追加的片段
		appended int
	}
	plans := make(map[int]*chunkPlan)
	last := v.groupCount - 1
	loadChunk := func(idx int) (*chunkPlan, error) {
		if p, ok := plans[idx]; ok {
			return p, nil
		}
		start, end := v.groupStart(idx), v.groupEnd(idx)
		packed := make([]byte, end-start)
		f, err := os.Open(src)
		if err != nil {
			return nil, err
		}
		_, err = f.ReadAt(packed, v.bodyOff+int64(start))
		f.Close()
		if err != nil {
			return nil, fmt.Errorf("读第 %d 块失败：%w", idx, err)
		}
		pvfDecryptProtected("mAIn", packed)
		data, err := pvfInflate(packed)
		if err != nil {
			return nil, fmt.Errorf("解压第 %d 块失败：%w", idx, err)
		}
		p := &chunkPlan{data: data}
		plans[idx] = p
		return p, nil
	}

	table := append([]byte(nil), v.table...)
	newRecords := make([][]byte, 0, len(norm))
	for i, e := range norm {
		if ridx := recordOf[i]; ridx >= 0 {
			// 覆盖：追加进它所属的那一块
			rec := v.table[ridx*pvfFileItemSize:]
			if int(int32(binary.LittleEndian.Uint32(rec[20:24]))) != e.DataType {
				return res, fmt.Errorf("片段 %s 不能改变现有条目类型", e.Path)
			}
			chunk := int(int32(binary.LittleEndian.Uint32(rec[8:12])))
			if chunk < 0 || chunk >= v.groupCount {
				return res, fmt.Errorf("片段 %s 的 chunkIndex=%d 越界", e.Path, chunk)
			}
			p, err := loadChunk(chunk)
			if err != nil {
				return res, err
			}
			off := len(p.data)
			p.data = append(p.data, e.Cells...)
			p.appended += len(e.Cells)
			base := ridx * pvfFileItemSize
			binary.LittleEndian.PutUint32(table[base+12:base+16], uint32(int32(off)))
			binary.LittleEndian.PutUint32(table[base+16:base+20], uint32(int32(len(e.Cells))))
			res.Covered++
			continue
		}
		// 织入：追加进最后一块，并生成一条新记录
		p, err := loadChunk(last)
		if err != nil {
			return res, err
		}
		off := len(p.data)
		p.data = append(p.data, e.Cells...)
		p.appended += len(e.Cells)
		dir, name := pvfSplitPath(e.Path)
		dirMagic := pvfAppendString(&strA, &strW, dir)
		nameMagic := pvfAppendString(&strA, &strW, name)
		rec := make([]byte, pvfFileItemSize)
		for j, val := range []int{nameMagic, dirMagic, last, off, len(e.Cells), e.DataType} {
			binary.LittleEndian.PutUint32(rec[j*4:], uint32(int32(val)))
		}
		newRecords = append(newRecords, rec)
		res.Woven++
	}

	// Repair legacy file-table-only insertions as well as this batch's paths.
	hashSection, err := pvfNativeIndex(src, v, table, newRecords, &strA, &strW)
	if err != nil {
		return res, err
	}
	needPool = needPool || len(strA) != len(v.strA) || len(strW) != len(v.strW)
	// ---- 重建组表 + body 段表 ----
	groups := append([]byte(nil), v.groups...)
	type bodySeg struct {
		off, size int64 // 源偏移/长度；newData 非 nil 时改用它
		newData   []byte
	}
	var segs []bodySeg
	newBodySize := 0
	for i := 0; i < v.groupCount; i++ {
		start, end := v.groupStart(i), v.groupEnd(i)
		if p, ok := plans[i]; ok {
			packed, err := pvfDeflate(p.data)
			if err != nil {
				return res, err
			}
			pvfDecryptProtected("mAIn", packed)
			segs = append(segs, bodySeg{newData: packed})
			newBodySize += len(packed)
			binary.LittleEndian.PutUint32(groups[i*pvfGroupItemSize+4:], uint32(int32(len(p.data))))
		} else {
			segs = append(segs, bodySeg{off: v.bodyOff + int64(start), size: int64(end - start)})
			newBodySize += end - start
		}
		binary.LittleEndian.PutUint32(groups[i*pvfGroupItemSize:], uint32(int32(newBodySize)))
	}
	res.TouchedChunks = len(plans)
	pvfDecryptProtected("Gidx", groups)

	// ---- 名字段与文件表：只有织入才变 ----
	nameSection := make([]byte, v.nameSize)
	{
		f, err := os.Open(src)
		if err != nil {
			return res, err
		}
		_, err = f.ReadAt(nameSection, v.nameOff)
		f.Close()
		if err != nil {
			return res, fmt.Errorf("读名字段失败：%w", err)
		}
	}
	if needPool {
		encA, err := pvfEncodePool(strA, "stAs", 0xe7adf7ea)
		if err != nil {
			return res, err
		}
		encW, err := pvfEncodePool(strW, "stWs", 0xb8dea7ac)
		if err != nil {
			return res, err
		}
		ns := append([]byte(nil), nameSection[:8]...)
		ns = append(ns, encA...)
		ns = append(ns, encW...)
		nameSection = ns
	}
	newFileCount := v.fileCount + len(newRecords)
	header := append([]byte(nil), v.header[:]...)
	binary.LittleEndian.PutUint32(header[24:28], uint32(int32(newFileCount)))
	binary.LittleEndian.PutUint32(header[32:36], uint32(int32(newBodySize)))
	binary.LittleEndian.PutUint32(header[40:44], uint32(int32(len(hashSection))))
	binary.LittleEndian.PutUint32(header[44:48], uint32(int32(len(nameSection))))
	pvfDecryptProtected("iNfO", header)

	// ---- 落盘 ----
	dstFile, err := os.OpenFile(dst, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o600)
	if err != nil {
		return res, err
	}
	defer func() {
		if retErr != nil {
			dstFile.Close()
			os.Remove(dst)
		}
	}()
	srcFile, err := os.Open(src)
	if err != nil {
		return res, err
	}
	defer srcFile.Close()
	section := func(off, size int64) error {
		if size <= 0 {
			return nil
		}
		if _, err := srcFile.Seek(off, io.SeekStart); err != nil {
			return err
		}
		_, err := io.CopyN(dstFile, srcFile, size)
		return err
	}
	if _, err := dstFile.Write(header); err != nil {
		return res, err
	}
	if _, err := dstFile.Write(table); err != nil {
		return res, err
	}
	for _, r := range newRecords {
		if _, err := dstFile.Write(r); err != nil {
			return res, err
		}
	}
	if _, err := dstFile.Write(hashSection); err != nil {
		return res, fmt.Errorf("写入原生路径索引失败：%w", err)
	}
	if _, err := dstFile.Write(nameSection); err != nil {
		return res, err
	}
	if _, err := dstFile.Write(groups); err != nil {
		return res, err
	}
	for _, s := range segs {
		if s.newData != nil {
			if _, err := dstFile.Write(s.newData); err != nil {
				return res, err
			}
			continue
		}
		if err := section(s.off, s.size); err != nil {
			return res, fmt.Errorf("拷贝 body 段（off=%d size=%d）失败：%w", s.off, s.size, err)
		}
	}
	if err := dstFile.Sync(); err != nil {
		return res, err
	}
	_ = st
	return res, dstFile.Close()
}

// pvfSplitPath 把 PVF 路径切成 (目录, 文件名)。
func pvfSplitPath(p string) (string, string) {
	i := strings.LastIndexByte(p, '/')
	if i < 0 {
		return "", p
	}
	return p[:i], p[i+1:]
}
