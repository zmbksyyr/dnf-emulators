package pvf

import (
	"bytes"
	"compress/zlib"
	"fmt"
	"os"
	"sync"
)

const poolPageSize = 64 << 10

// 两个紧凑数组代替大容量 Go map；同哈希按原文件下标排序，保留首条命中语义。
type compactPathIndex struct {
	hashes  []uint64
	indices []uint32
}

func (p compactPathIndex) Len() int { return len(p.hashes) }
func (p compactPathIndex) Less(i, j int) bool {
	if p.hashes[i] == p.hashes[j] {
		return p.indices[i] < p.indices[j]
	}
	return p.hashes[i] < p.hashes[j]
}
func (p compactPathIndex) Swap(i, j int) {
	p.hashes[i], p.hashes[j] = p.hashes[j], p.hashes[i]
	p.indices[i], p.indices[j] = p.indices[j], p.indices[i]
}

// 压缩字符串池不落盘，缓存只保留最近使用的页面；原始字符串字节完全保留。
type compactPool struct {
	pages [][]byte
	size  int
	mu    sync.Mutex
	cache map[int][]byte
	order []int
}

func packPool(raw []byte) (*compactPool, error) {
	p := &compactPool{size: len(raw), cache: make(map[int][]byte)}
	var buf bytes.Buffer
	w, err := zlib.NewWriterLevel(&buf, zlib.BestSpeed)
	if err != nil {
		return nil, err
	}
	for start := 0; start < len(raw); start += poolPageSize {
		buf.Reset()
		w.Reset(&buf)
		if _, err := w.Write(raw[start:min(start+poolPageSize, len(raw))]); err != nil {
			return nil, err
		}
		if err := w.Close(); err != nil {
			return nil, err
		}
		p.pages = append(p.pages, bytes.Clone(buf.Bytes()))
	}
	return p, nil
}

func (p *compactPool) page(index int) []byte {
	if b := p.cache[index]; b != nil {
		return b
	}
	b, err := zlibBytes(p.pages[index])
	if err != nil {
		panic("内部字符串池压缩数据损坏：" + err.Error())
	}
	if len(p.order) >= 128 {
		delete(p.cache, p.order[0])
		p.order = p.order[1:]
	}
	p.order = append(p.order, index)
	p.cache[index] = b
	return b
}

func (p *compactPool) text(start int, wide bool) string {
	if p == nil || start < 0 || start >= p.size {
		return ""
	}
	p.mu.Lock()
	defer p.mu.Unlock()
	var raw []byte
	step := 1
	if wide {
		step = 2
	}
	for pos := start; pos+step <= p.size; {
		page := p.page(pos / poolPageSize)
		offset := pos % poolPageSize
		end := offset
		for end+step <= len(page) {
			if page[end] == 0 && (!wide || page[end+1] == 0) {
				raw = append(raw, page[offset:end]...)
				if wide {
					return decodeUTF16LE(raw)
				}
				return readUTF8String(append(raw, 0), 0)
			}
			end += step
		}
		raw = append(raw, page[offset:end]...)
		pos += end - offset
	}
	if wide {
		return decodeUTF16LE(raw)
	}
	return ""
}

func (p *compactPool) bytes() []byte {
	if p == nil {
		return nil
	}
	out := make([]byte, 0, p.size)
	for _, packed := range p.pages {
		b, err := zlibBytes(packed)
		if err != nil {
			panic("内部字符串池压缩数据损坏：" + err.Error())
		}
		out = append(out, b...)
	}
	return out
}

// 持有原始文件句柄，只缓存外层 AES 已解密的区段前缀（总量小于 1 MiB）。
type archiveSource struct {
	file     *os.File
	info     os.FileInfo
	prefixes map[int][]byte
}

func (s *archiveSource) read(start, size int) ([]byte, error) {
	info, err := s.file.Stat()
	if err != nil {
		return nil, err
	}
	if info.Size() != s.info.Size() || !info.ModTime().Equal(s.info.ModTime()) {
		return nil, fmt.Errorf("客户端 PVF 已变化，请重新打开 GM")
	}
	b := make([]byte, size)
	if _, err := s.file.ReadAt(b, int64(start)); err != nil {
		return nil, err
	}
	const segmentSize = 0xa00000
	for segment := start / segmentSize; segment <= (start+size-1)/segmentSize; segment++ {
		prefix := s.prefixes[segment]
		lo, hi := max(start, segment*segmentSize), min(start+size, segment*segmentSize+len(prefix))
		if lo < hi {
			copy(b[lo-start:hi-start], prefix[lo-segment*segmentSize:hi-segment*segmentSize])
		}
	}
	return b, nil
}

func (a *Archive) archiveBytes(start, size int) ([]byte, error) {
	if start < 0 || size < 0 || int64(start)+int64(size) > a.snapshot.Size {
		return nil, fmt.Errorf("PVF 读取范围越界")
	}
	if a.source != nil {
		return a.source.read(start, size)
	}
	return bytes.Clone(a.data[start : start+size]), nil
}

// 仅工具写出/导出接口才按需恢复完整缓冲区，日常 GM 查询不会进入此路径。
func (a *Archive) materialize() error {
	if a.data == nil {
		b, err := a.archiveBytes(0, int(a.snapshot.Size))
		if err != nil {
			return err
		}
		a.data = b
	}
	if a.poolA != nil {
		a.strA = a.poolA.bytes()
		a.poolA = nil
	}
	if a.poolW != nil {
		a.strW = a.poolW.bytes()
		a.poolW = nil
	}
	return nil
}
