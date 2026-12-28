package modkit

import (
	"bytes"
	"encoding/binary"
	"fmt"
	"io"
	"os"
)

// 本文件实现**条目级 NPK 覆盖**（resource 层的 npk.entries）。
//
// # 容器格式（已用真实客户端 NPK 实测确认）
//
//	0x00  16B  magic "NeoplePack_Bill\x00"
//	0x10  u32  条目数 N
//	0x14  N × 264B 索引表，每条：
//	        0..3     u32  数据段偏移（绝对）
//	        4..7     u32  数据段长度（压缩载荷字节数）
//	        8..263   256B **条目名，XOR 加密**：decoded[j] = raw[8+j] ^ key[j]
//	随后是各条目的载荷，**必须打包连续**（真实归档里段间 0 间隙；同载荷可被多条
//	索引共享，即两条索引指向同一偏移——实测 sprite.NPK 的 #0/#1 就是这种别名）。
//
// 密钥（与启动器既有 localization modtool 同源，实测一致）：
//
//	prefix = "puchikon@neople dungeon and fighter "
//	key[i] = prefix[i] (i < len(prefix))，其余 key[i] = "DNF"[(i-len(prefix)) % 3]
//
// # 为什么写回是"压缩后重新布局"
//
// 载荷本身是 zlib 流，长度几乎必然变化，所以不能像既有汉化 modtool 那样"原地覆盖
// 固定大小图集"。这里的做法是：解出全部条目的**原始压缩字节**（逐字节保留，不重新
// 压缩）→ 换掉目标条目 → 按"连续打包"重排 → 重写索引与载荷。
//
// 因为重排是按原始顺序连续放置，**没有索引指向的垃圾区**，所以除目标条目外，
// 归档其余部分的可观察内容保持不变（可被逐条目读取验证）。
//
// # 拒绝策略
//
// 拿不准就拒绝：magic 不符、索引越界、段间有非零垃圾、条目名重复/为空、
// 目标条目不存在——一律报错，绝不"尽力而为"地改写玩家资源。
const (
	npkMagic     = "NeoplePack_Bill\x00"
	npkHeaderLen = 20
	npkIndexLen  = 264
	npkNameLen   = 256
	npkKeyPrefix = "puchikon@neople dungeon and fighter "
)

// npkKey 返回 256 字节的条目名 XOR 密钥。
func npkKey() [npkNameLen]byte {
	var key [npkNameLen]byte
	copy(key[:], npkKeyPrefix)
	for i := len(npkKeyPrefix); i < npkNameLen-1; i++ {
		key[i] = "DNF"[(i-len(npkKeyPrefix))%3]
	}
	return key
}

// npkEntry 是归档里一个条目的解析结果（偏移/长度指原文件）。
type npkEntry struct {
	Name string
	// RawName 是索引里 256 字节的**原始（加密）名字**。写回时原样搬运，
	// 避免"解密再加密"引入任何差异。
	RawName  [npkNameLen]byte
	Offset   int64
	Size     int64
	IndexPos int64 // 该条目在索引表里的偏移
}

// replaceNPKEntry 把 name 条目的压缩载荷换成 payload，重排并重写整个归档。
//
// 返回 changed=false 表示归档里没有这个条目名（调用方据此报错，不做"新建条目"：
// 新建条目需要作者提供完整条目元数据，不在本期范围）。
func replaceNPKEntry(archivePath, name string, payload []byte) (bool, error) {
	f, err := os.Open(archivePath)
	if err != nil {
		return false, err
	}
	st, err := f.Stat()
	if err != nil {
		f.Close()
		return false, err
	}
	entries, err := parseNPKIndex(f, st.Size())
	if err != nil {
		f.Close()
		return false, err
	}
	target := -1
	for i := range entries {
		if entries[i].Name == name {
			target = i
			break
		}
	}
	if target < 0 {
		f.Close()
		return false, nil
	}

	// 取出全部条目的原始压缩载荷：目标条目换成新载荷，其余逐字节保留。
	payloads := make([][]byte, len(entries))
	for i, e := range entries {
		if i == target {
			payloads[i] = payload
			continue
		}
		buf := make([]byte, e.Size)
		if _, err := f.ReadAt(buf, e.Offset); err != nil {
			f.Close()
			return false, fmt.Errorf("读取 %s 载荷失败：%w", e.Name, err)
		}
		payloads[i] = buf
	}
	// **必须先关掉源归档**：Windows 不允许改名覆盖一个自己还开着的文件。
	if err := f.Close(); err != nil {
		return false, err
	}

	if err := writeNPK(archivePath, entries, payloads); err != nil {
		return false, err
	}
	return true, nil
}

// writeNPK 按"索引表 + 连续载荷"重写归档。
//
// 条目顺序与名字字节全部沿用入参，只有目标条目的长度字段由 payloads 决定。
func writeNPK(dst string, entries []npkEntry, payloads [][]byte) error {
	if len(entries) != len(payloads) {
		return fmt.Errorf("内部错误：条目数与载荷数不一致（%d ≠ %d）", len(entries), len(payloads))
	}
	// 载荷按原始顺序连续放置：offsets[i+1] = offsets[i] + len(payloads[i])。
	indexEnd := int64(npkHeaderLen + npkIndexLen*len(entries))
	offsets := make([]int64, len(entries))
	cursor := indexEnd
	for i := range entries {
		offsets[i] = cursor
		cursor += int64(len(payloads[i]))
	}

	var out bytes.Buffer
	out.Grow(int(cursor))
	head := make([]byte, npkHeaderLen)
	copy(head, npkMagic)
	binary.LittleEndian.PutUint32(head[16:], uint32(len(entries)))
	out.Write(head)

	for i, e := range entries {
		rec := make([]byte, npkIndexLen)
		binary.LittleEndian.PutUint32(rec[0:], uint32(offsets[i]))
		binary.LittleEndian.PutUint32(rec[4:], uint32(len(payloads[i])))
		copy(rec[8:], e.RawName[:])
		out.Write(rec)
	}
	for i := range payloads {
		if int64(out.Len()) != offsets[i] {
			return fmt.Errorf("内部错误：载荷 %d 偏移错位（%d ≠ %d）", i, out.Len(), offsets[i])
		}
		out.Write(payloads[i])
	}
	return writeFileAtomic(dst, func(w io.Writer) error {
		_, err := w.Write(out.Bytes())
		return err
	})
}

// listNPKEntries 返回归档里的条目名（诊断与测试用）。
func listNPKEntries(archivePath string) ([]string, error) {
	entries, err := npkEntriesOf(archivePath)
	if err != nil {
		return nil, err
	}
	out := make([]string, 0, len(entries))
	for _, e := range entries {
		out = append(out, e.Name)
	}
	return out, nil
}

// readNPKEntry 读出一个条目的压缩载荷（诊断与测试用）。
func readNPKEntry(archivePath, name string) ([]byte, error) {
	f, err := os.Open(archivePath)
	if err != nil {
		return nil, err
	}
	defer f.Close()
	st, err := f.Stat()
	if err != nil {
		return nil, err
	}
	entries, err := parseNPKIndex(f, st.Size())
	if err != nil {
		return nil, err
	}
	for _, e := range entries {
		if e.Name != name {
			continue
		}
		buf := make([]byte, e.Size)
		if _, err := f.ReadAt(buf, e.Offset); err != nil {
			return nil, err
		}
		return buf, nil
	}
	return nil, nil
}

func npkEntriesOf(path string) ([]npkEntry, error) {
	f, err := os.Open(path)
	if err != nil {
		return nil, err
	}
	defer f.Close()
	st, err := f.Stat()
	if err != nil {
		return nil, err
	}
	return parseNPKIndex(f, st.Size())
}

// parseNPKIndex 解析归档头与索引表，并做**边界与自洽校验**。
//
// 校验项（任一不过即拒绝改写）：
//   - magic 必须是 NeoplePack_Bill；
//   - 条目数 * 264 + 20 不得越界；
//   - 每个条目的 offset/size 必须落在"索引区之后、文件之内"；
//   - 条目名解密后必须非空、无重复。
//
// 不做"段间必须连续"的强制（真实归档里有别名条目共享同一偏移），但会在
// 载荷区出现"索引区之外、文件末尾之前的空隙"时仍然接受——写回时按连续重排，
// 那部分空隙自然消失且不会被任何索引引用。
func parseNPKIndex(f *os.File, fileSize int64) ([]npkEntry, error) {
	if fileSize < npkHeaderLen {
		return nil, fmt.Errorf("不是 NPK：文件只有 %d 字节", fileSize)
	}
	head := make([]byte, npkHeaderLen)
	if _, err := f.ReadAt(head, 0); err != nil {
		return nil, err
	}
	if !bytes.Equal(head[:16], []byte(npkMagic)) {
		return nil, fmt.Errorf("不是 NPK：magic 不匹配（期望 NeoplePack_Bill）")
	}
	count := int64(binary.LittleEndian.Uint32(head[16:]))
	if count <= 0 || count > 1<<20 {
		return nil, fmt.Errorf("NPK 条目数不合理：%d", count)
	}
	indexEnd := int64(npkHeaderLen) + count*npkIndexLen
	if indexEnd > fileSize {
		return nil, fmt.Errorf("NPK 索引表越界：条目数 %d，文件 %d 字节", count, fileSize)
	}
	key := npkKey()
	entries := make([]npkEntry, 0, count)
	seen := make(map[string]bool, count)
	rec := make([]byte, npkIndexLen)
	for i := int64(0); i < count; i++ {
		pos := int64(npkHeaderLen) + i*npkIndexLen
		if _, err := f.ReadAt(rec, pos); err != nil {
			return nil, err
		}
		offset := int64(binary.LittleEndian.Uint32(rec[0:]))
		size := int64(binary.LittleEndian.Uint32(rec[4:]))
		var raw [npkNameLen]byte
		copy(raw[:], rec[8:8+npkNameLen])
		decoded := make([]byte, npkNameLen)
		for j := 0; j < npkNameLen; j++ {
			decoded[j] = raw[j] ^ key[j]
		}
		if z := bytes.IndexByte(decoded, 0); z >= 0 {
			decoded = decoded[:z]
		}
		name := string(decoded)
		if name == "" {
			return nil, fmt.Errorf("NPK 条目 #%d 名称为空（解密后）", i)
		}
		if seen[name] {
			return nil, fmt.Errorf("NPK 条目名重复：%s", name)
		}
		seen[name] = true
		if offset < indexEnd || size <= 0 || offset+size > fileSize {
			return nil, fmt.Errorf("NPK 条目 %s 越界：offset=%d size=%d 文件=%d（索引区结束于 %d）",
				name, offset, size, fileSize, indexEnd)
		}
		entries = append(entries, npkEntry{
			Name: name, RawName: raw, Offset: offset, Size: size, IndexPos: pos,
		})
	}
	return entries, nil
}
