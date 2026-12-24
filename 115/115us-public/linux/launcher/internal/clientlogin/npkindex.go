// [115US-NEW:clientlogin] 二开新增：匹配 DFO.exe 原生读取逻辑的 NpkIndex.etc 指纹缓存与自动重建。
package clientlogin

import (
	"bytes"
	"compress/zlib"
	"encoding/binary"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"runtime"
	"sort"
	"strings"
	"sync"
	"time"
)

const (
	npkMagic            = "NeoplePack_Bill\x00"
	npkHeaderLen        = 20
	npkRecordLen        = 264
	npkNameLen          = 256
	npkMaxEntries       = 1 << 20
	npkKeyPrefix        = "puchikon@neople dungeon and fighter "
	npkIndexFileName    = "NpkIndex.etc"
	npkIndexMetaName    = ".npkindex.meta.json"
	npkIndexMetaVersion = 1
)

// NpkIndexStatus 描述启动前 NpkIndex.etc 检查或重建的结果。
type NpkIndexStatus struct {
	Action    string // "hit" | "rebuilt" | "skipped" | "fallback"
	Packs     int
	Entries   int
	ElapsedMs int64
	Reason    string
}

type npkFileMeta struct {
	Name    string `json:"name"`
	Size    int64  `json:"size"`
	ModTime int64  `json:"mtime_ns"`
}

type npkIndexMeta struct {
	Version      int           `json:"version"`
	IndexSize    int64         `json:"index_size"`
	IndexModTime int64         `json:"index_mtime_ns"`
	Entries      int           `json:"entries"`
	Files        []npkFileMeta `json:"files"`
}

// NpkIndexEntry 表示单个 IMG 条目在 NpkIndex.etc 中的索引记录。
type NpkIndexEntry struct {
	Name   []byte
	Offset uint32
	Size   uint32
}

// NpkIndexPack 表示单个 NPK 在 NpkIndex.etc 中的索引段（供重建与格式校验使用）。
type NpkIndexPack struct {
	RelPath string
	Entries []NpkIndexEntry
}

func makeNPKKey() [npkNameLen]byte {
	var key [npkNameLen]byte
	copy(key[:], npkKeyPrefix)
	for i := len(npkKeyPrefix); i < npkNameLen-1; i++ {
		key[i] = "DNF"[(i-len(npkKeyPrefix))%3]
	}
	return key
}

// EnsureNpkIndex 校验并维护 ImagePacks2\NpkIndex.etc：
//   - 若目录内所有 *.npk 的名称/大小/修改时间以及 NpkIndex.etc 自身元数据均与上次记录一致，
//     直接命中热启动缓存（<100ms），保留 NpkIndex.etc 让 DFO.exe 单文件顺序读取；
//   - 若索引缺失或任意 *.npk 有增删改，先删除旧索引避免闪退，再按 DFO.exe 原生格式重建；
//   - 若重建过程中发现异常 NPK 等情况，安全删除残留索引并回退 DFO.exe 原生扫盘。
func EnsureNpkIndex(clientPath string) (NpkIndexStatus, error) {
	t0 := time.Now()
	clientDir := filepath.Dir(clientPath)

	// 客户端根目录若残留旧版 NpkIndex.etc，一并清理。
	rootIdx := filepath.Join(clientDir, npkIndexFileName)
	if err := os.Remove(rootIdx); err != nil && !errors.Is(err, os.ErrNotExist) {
		return NpkIndexStatus{}, fmt.Errorf("清理过期 NPK 索引失败（%s）：请先关闭正在运行的游戏再启动", rootIdx)
	}

	imgDir := filepath.Join(clientDir, "ImagePacks2")
	st, err := os.Stat(imgDir)
	if err != nil || !st.IsDir() {
		return NpkIndexStatus{Action: "skipped", ElapsedMs: time.Since(t0).Milliseconds()}, nil
	}

	files, err := collectNPKFiles(imgDir)
	if err != nil {
		return NpkIndexStatus{Action: "fallback", Reason: err.Error(), ElapsedMs: time.Since(t0).Milliseconds()}, nil
	}
	if len(files) == 0 {
		return NpkIndexStatus{Action: "skipped", ElapsedMs: time.Since(t0).Milliseconds()}, nil
	}

	indexPath := filepath.Join(imgDir, npkIndexFileName)
	metaPath := filepath.Join(imgDir, npkIndexMetaName)

	if entries, hit := checkNpkIndexCache(indexPath, metaPath, files); hit {
		return NpkIndexStatus{
			Action:    "hit",
			Packs:     len(files),
			Entries:   entries,
			ElapsedMs: time.Since(t0).Milliseconds(),
		}, nil
	}

	// 缓存未命中：先删除可能过期的 NpkIndex.etc，被游戏占用时直接阻断并返回明确提示。
	if err := os.Remove(indexPath); err != nil && !errors.Is(err, os.ErrNotExist) {
		return NpkIndexStatus{}, fmt.Errorf("清理过期 NPK 索引失败（%s）：请先关闭正在运行的游戏再启动", indexPath)
	}
	_ = os.Remove(metaPath)

	totalEntries, err := buildNpkIndexFile(imgDir, indexPath, metaPath, files)
	if err != nil {
		_ = os.Remove(indexPath)
		_ = os.Remove(metaPath)
		return NpkIndexStatus{
			Action:    "fallback",
			Packs:     len(files),
			Reason:    err.Error(),
			ElapsedMs: time.Since(t0).Milliseconds(),
		}, nil
	}

	return NpkIndexStatus{
		Action:    "rebuilt",
		Packs:     len(files),
		Entries:   totalEntries,
		ElapsedMs: time.Since(t0).Milliseconds(),
	}, nil
}

func collectNPKFiles(imgDir string) ([]npkFileMeta, error) {
	des, err := os.ReadDir(imgDir)
	if err != nil {
		return nil, err
	}
	files := make([]npkFileMeta, 0, len(des))
	for _, de := range des {
		if de.IsDir() {
			continue
		}
		name := de.Name()
		if !strings.EqualFold(filepath.Ext(name), ".npk") {
			continue
		}
		info, err := de.Info()
		if err != nil {
			return nil, err
		}
		if !info.Mode().IsRegular() {
			continue
		}
		files = append(files, npkFileMeta{
			Name:    name,
			Size:    info.Size(),
			ModTime: info.ModTime().UnixNano(),
		})
	}
	// 与 NTFS FindFirstFileW 遍历及 DFO.exe 首命中覆盖顺序保持一致。
	sort.Slice(files, func(i, j int) bool {
		li := strings.ToLower(files[i].Name)
		lj := strings.ToLower(files[j].Name)
		if li != lj {
			return li < lj
		}
		return files[i].Name < files[j].Name
	})
	return files, nil
}

func checkNpkIndexCache(indexPath, metaPath string, files []npkFileMeta) (int, bool) {
	idxInfo, err := os.Stat(indexPath)
	if err != nil || idxInfo.IsDir() || idxInfo.Size() < 8 {
		return 0, false
	}
	raw, err := os.ReadFile(metaPath)
	if err != nil {
		return 0, false
	}
	var meta npkIndexMeta
	if err := json.Unmarshal(raw, &meta); err != nil {
		return 0, false
	}
	if meta.Version != npkIndexMetaVersion {
		return 0, false
	}
	if meta.IndexSize != idxInfo.Size() || meta.IndexModTime != idxInfo.ModTime().UnixNano() {
		return 0, false
	}
	if len(meta.Files) != len(files) {
		return 0, false
	}
	for i := range files {
		if meta.Files[i] != files[i] {
			return 0, false
		}
	}
	return meta.Entries, true
}

func buildNpkIndexFile(imgDir, indexPath, metaPath string, files []npkFileMeta) (int, error) {
	packs, totalEntries, err := parseAllNPKHeaders(imgDir, files)
	if err != nil {
		return 0, err
	}
	encoded, err := EncodeNpkIndex(packs)
	if err != nil {
		return 0, err
	}
	if err := writeAtomicBytes(indexPath, encoded); err != nil {
		return 0, err
	}
	idxInfo, err := os.Stat(indexPath)
	if err != nil {
		return 0, err
	}
	meta := npkIndexMeta{
		Version:      npkIndexMetaVersion,
		IndexSize:    idxInfo.Size(),
		IndexModTime: idxInfo.ModTime().UnixNano(),
		Entries:      totalEntries,
		Files:        files,
	}
	metaBytes, err := json.Marshal(meta)
	if err != nil {
		return 0, err
	}
	if err := writeAtomicBytes(metaPath, metaBytes); err != nil {
		return 0, err
	}
	return totalEntries, nil
}

func parseAllNPKHeaders(imgDir string, files []npkFileMeta) ([]NpkIndexPack, int, error) {
	packs := make([]NpkIndexPack, len(files))
	key := makeNPKKey()

	workers := runtime.NumCPU()
	if workers < 2 {
		workers = 2
	} else if workers > 8 {
		workers = 8
	}
	if workers > len(files) {
		workers = len(files)
	}

	jobs := make(chan int, len(files))
	for i := range files {
		jobs <- i
	}
	close(jobs)

	var (
		wg       sync.WaitGroup
		errMu    sync.Mutex
		firstErr error
	)
	for w := 0; w < workers; w++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			for idx := range jobs {
				errMu.Lock()
				failed := firstErr != nil
				errMu.Unlock()
				if failed {
					return
				}
				p, err := parseSingleNPKHeader(filepath.Join(imgDir, files[idx].Name), files[idx].Name, files[idx].Size, &key)
				if err != nil {
					errMu.Lock()
					if firstErr == nil {
						firstErr = err
					}
					errMu.Unlock()
					return
				}
				packs[idx] = p
			}
		}()
	}
	wg.Wait()
	if firstErr != nil {
		return nil, 0, firstErr
	}

	totalEntries := 0
	for i := range packs {
		totalEntries += len(packs[i].Entries)
	}
	return packs, totalEntries, nil
}

func parseSingleNPKHeader(path, name string, fileSize int64, key *[npkNameLen]byte) (NpkIndexPack, error) {
	f, err := os.Open(path)
	if err != nil {
		return NpkIndexPack{}, err
	}
	defer f.Close()

	var hdr [npkHeaderLen]byte
	if _, err := io.ReadFull(f, hdr[:]); err != nil {
		return NpkIndexPack{}, fmt.Errorf("读取 %s 头失败：%w", name, err)
	}
	if !bytes.Equal(hdr[:16], []byte(npkMagic)) {
		return NpkIndexPack{}, fmt.Errorf("%s 非法 magic", name)
	}
	count := int(binary.LittleEndian.Uint32(hdr[16:20]))
	if count < 0 || count > npkMaxEntries {
		return NpkIndexPack{}, fmt.Errorf("%s 条目数异常：%d", name, count)
	}
	indexEnd := int64(npkHeaderLen) + int64(count)*int64(npkRecordLen)
	if indexEnd > fileSize {
		return NpkIndexPack{}, fmt.Errorf("%s 索引越界", name)
	}

	entries := make([]NpkIndexEntry, 0, count)
	if count > 0 {
		buf := make([]byte, count*npkRecordLen)
		if _, err := io.ReadFull(f, buf); err != nil {
			return NpkIndexPack{}, fmt.Errorf("读取 %s 索引表失败：%w", name, err)
		}
		var dec [npkNameLen]byte
		for i := 0; i < count; i++ {
			rec := buf[i*npkRecordLen : (i+1)*npkRecordLen]
			off := binary.LittleEndian.Uint32(rec[0:4])
			sz := binary.LittleEndian.Uint32(rec[4:8])
			if int64(off) < indexEnd || int64(off)+int64(sz) > fileSize {
				return NpkIndexPack{}, fmt.Errorf("%s 条目 #%d 偏移越界", name, i)
			}
			for j := 0; j < npkNameLen; j++ {
				b := rec[8+j] ^ key[j]
				if b == 0 {
					dec[j] = 0
					nameBytes := make([]byte, j)
					copy(nameBytes, dec[:j])
					if len(nameBytes) == 0 {
						return NpkIndexPack{}, fmt.Errorf("%s 条目 #%d 名称为空", name, i)
					}
					entries = append(entries, NpkIndexEntry{
						Name:   nameBytes,
						Offset: off,
						Size:   sz,
					})
					break
				}
				dec[j] = b
				if j == npkNameLen-1 {
					nameBytes := make([]byte, npkNameLen)
					copy(nameBytes, dec[:])
					entries = append(entries, NpkIndexEntry{
						Name:   nameBytes,
						Offset: off,
						Size:   sz,
					})
				}
			}
		}
	}

	return NpkIndexPack{
		RelPath: "imagepacks2/" + name,
		Entries: entries,
	}, nil
}

// EncodeNpkIndex 按 DFO.exe sub_14701CF90 格式打包、zlib 压缩并混淆生成 NpkIndex.etc 字节流。
func EncodeNpkIndex(packs []NpkIndexPack) ([]byte, error) {
	rawSize := 0
	for i := range packs {
		rawSize += 8 + len(packs[i].RelPath)
		for _, e := range packs[i].Entries {
			rawSize += 4 + len(e.Name) + 8
		}
	}
	if uint64(rawSize) > 0xffffffff {
		return nil, errors.New("NpkIndex 原始数据超过 4GB 上限")
	}

	raw := make([]byte, 0, rawSize)
	var u32 [4]byte
	for i := range packs {
		binary.LittleEndian.PutUint32(u32[:], uint32(len(packs[i].Entries)))
		raw = append(raw, u32[:]...)
		binary.LittleEndian.PutUint32(u32[:], uint32(len(packs[i].RelPath)))
		raw = append(raw, u32[:]...)
		raw = append(raw, packs[i].RelPath...)
		for _, e := range packs[i].Entries {
			binary.LittleEndian.PutUint32(u32[:], uint32(len(e.Name)))
			raw = append(raw, u32[:]...)
			raw = append(raw, e.Name...)
			binary.LittleEndian.PutUint32(u32[:], e.Offset)
			raw = append(raw, u32[:]...)
			binary.LittleEndian.PutUint32(u32[:], e.Size)
			raw = append(raw, u32[:]...)
		}
	}

	var compBuf bytes.Buffer
	zw, err := zlib.NewWriterLevel(&compBuf, zlib.DefaultCompression)
	if err != nil {
		return nil, err
	}
	if _, err := zw.Write(raw); err != nil {
		_ = zw.Close()
		return nil, err
	}
	if err := zw.Close(); err != nil {
		return nil, err
	}

	comp := compBuf.Bytes()
	if uint64(len(comp)) > 0xffffffff {
		return nil, errors.New("NpkIndex 压缩数据超过 4GB 上限")
	}
	for i, b := range comp {
		comp[i] = (((b ^ 0xaa) + byte((7*uint64(i))&0xff)) & 0xff) ^ 0xaa
	}

	out := make([]byte, 8+len(comp))
	binary.LittleEndian.PutUint32(out[0:4], uint32(len(raw)))
	binary.LittleEndian.PutUint32(out[4:8], uint32(len(comp)))
	copy(out[8:], comp)
	return out, nil
}

// DecodeNpkIndex 解密、解压并解析 NpkIndex.etc（用于单元测试与格式校验）。
func DecodeNpkIndex(data []byte) ([]NpkIndexPack, error) {
	if len(data) < 8 {
		return nil, fmt.Errorf("NpkIndex 长度不足：%d", len(data))
	}
	uncompSz := binary.LittleEndian.Uint32(data[0:4])
	compSz := binary.LittleEndian.Uint32(data[4:8])
	if int(compSz) != len(data)-8 {
		return nil, fmt.Errorf("NpkIndex 压缩长度不匹配：header=%d actual=%d", compSz, len(data)-8)
	}
	dec := make([]byte, len(data)-8)
	for i, b := range data[8:] {
		dec[i] = (((b ^ 0xaa) - byte((7*uint64(i))&0xff)) & 0xff) ^ 0xaa
	}
	zr, err := zlib.NewReader(bytes.NewReader(dec))
	if err != nil {
		return nil, err
	}
	defer zr.Close()
	raw, err := io.ReadAll(zr)
	if err != nil {
		return nil, err
	}
	if len(raw) != int(uncompSz) {
		return nil, fmt.Errorf("NpkIndex 解压长度不匹配：header=%d actual=%d", uncompSz, len(raw))
	}

	var packs []NpkIndexPack
	pos := 0
	for pos < len(raw) {
		if pos+8 > len(raw) {
			return nil, fmt.Errorf("NpkIndex 在偏移 %d 截断", pos)
		}
		cnt := int(binary.LittleEndian.Uint32(raw[pos : pos+4]))
		plen := int(binary.LittleEndian.Uint32(raw[pos+4 : pos+8]))
		pos += 8
		if pos+plen > len(raw) {
			return nil, fmt.Errorf("NpkIndex 路径在偏移 %d 越界", pos)
		}
		relPath := string(raw[pos : pos+plen])
		pos += plen

		entries := make([]NpkIndexEntry, 0, cnt)
		for i := 0; i < cnt; i++ {
			if pos+4 > len(raw) {
				return nil, fmt.Errorf("NpkIndex 条目长度在偏移 %d 越界", pos)
			}
			elen := int(binary.LittleEndian.Uint32(raw[pos : pos+4]))
			pos += 4
			if pos+elen+8 > len(raw) {
				return nil, fmt.Errorf("NpkIndex 条目内容在偏移 %d 越界", pos)
			}
			ename := make([]byte, elen)
			copy(ename, raw[pos:pos+elen])
			pos += elen
			off := binary.LittleEndian.Uint32(raw[pos : pos+4])
			sz := binary.LittleEndian.Uint32(raw[pos+4 : pos+8])
			pos += 8
			entries = append(entries, NpkIndexEntry{Name: ename, Offset: off, Size: sz})
		}
		packs = append(packs, NpkIndexPack{RelPath: relPath, Entries: entries})
	}
	return packs, nil
}

func writeAtomicBytes(dst string, data []byte) error {
	tmp := dst + ".tmp"
	f, err := os.OpenFile(tmp, os.O_CREATE|os.O_TRUNC|os.O_WRONLY, 0o644)
	if err != nil {
		return err
	}
	if _, err := f.Write(data); err != nil {
		_ = f.Close()
		_ = os.Remove(tmp)
		return err
	}
	if err := f.Sync(); err != nil {
		_ = f.Close()
		_ = os.Remove(tmp)
		return err
	}
	if err := f.Close(); err != nil {
		_ = os.Remove(tmp)
		return err
	}
	if err := os.Rename(tmp, dst); err != nil {
		_ = os.Remove(tmp)
		return err
	}
	return nil
}
