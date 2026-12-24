package pvf

import (
	"bytes"
	"crypto/sha256"
	"dfolauncher/gm/internal/servercompat/savecontract"
	"encoding/hex"
	"errors"
	"fmt"
	"hash/maphash"
	"iter"
	"sort"
	"sync"
	"time"
)

const (
	headerSize     = 0x30
	fileItemSize   = 0x18
	groupItemSize  = 8
	magicSignature = 0x69706B6E
)

type ArchiveFormat string

const (
	// FormatNKPI 表示旧版 DNF PVF `nkpi` 归档格式。
	FormatNKPI ArchiveFormat = "nkpi"
	// FormatProtectedNKPI 表示 23.4.15.0 之后使用 UTF-16 seed 密钥流的 `nkpi` 归档格式。
	FormatProtectedNKPI ArchiveFormat = "protected_nkpi"
	// FormatDFO20260901 is the inner archive of the supplied 2.38.2.34 client.
	// The RSA/AES outer layer must first be removed into a separate file.
	FormatDFO20260901 ArchiveFormat = "dfo_20260901_inner"
)

var (
	ErrInvalidArchive = errors.New("pvf archive is invalid")
	ErrFileNotFound   = errors.New("pvf file not found")
)

type ArchiveSnapshot struct {
	Format       ArchiveFormat `json:"format"`
	Path         string        `json:"path"`
	Size         int64         `json:"size"`
	Checksum     string        `json:"checksum"`
	LoadedAt     string        `json:"loaded_at"`
	FileCount    int           `json:"file_count"`
	GroupCount   int           `json:"group_count"`
	CachedChunks int           `json:"cached_chunks"`
	CachedTexts  int           `json:"cached_texts"`
}

// SaveIdentity 返回与客户端资源哈希独立的服务端存档契约身份。
func (a ArchiveSnapshot) SaveIdentity() string { return savecontract.Identity() }

type PreloadResult struct {
	Groups int `json:"groups"`
	Cached int `json:"cached"`
}

type File struct {
	Index       int    `json:"index"`
	Path        string `json:"path"`
	Name        string `json:"name"`
	ArchivePath string `json:"archive_path"`
	DataType    int    `json:"data_type"`
	Size        int    `json:"size"`
}

type Archive struct {
	snapshot Snapshot
	format   ArchiveFormat
	header   pvfHeader

	// data 是启动期读入的完整 PVF 字节，后续查询不再访问磁盘。
	data   []byte
	files  []File
	items  []fileItem
	groups []groupItem

	// pathIdx 保存归一化路径到文件表下标的映射，查询时避免扫描目录。
	pathIdx      map[string]int
	compactIndex bool
	pathSeed     maphash.Seed
	compactPaths compactPathIndex
	bodyOff      int
	strA         []byte
	strW         []byte
	source       *archiveSource
	poolA, poolW *compactPool

	// chunks 缓存已解密解压的 body chunk，texts 缓存已解码的脚本文本。
	chunks             sync.Map
	texts              sync.Map
	cacheMu            sync.Mutex
	cacheLimit         int
	cacheBytes         int
	localization       map[string]map[string]localizedText
	localizationPacked map[string][]byte
}

// LimitCache 在归档开始读取前设置解压缓存预算；启用后脚本文本不常驻内存。
func (a *Archive) LimitCache(bytes int) {
	a.cacheLimit = bytes
}

// BeginBulkRead 仅用于启动期的串行全量扫描，暂存原始字符串池，
// 避免随机路径查询反复解压字符串页；结束后继续使用原有紧凑池。
func (a *Archive) BeginBulkRead() func() {
	previousA, previousW := a.strA, a.strW
	if a.poolA != nil && a.strA == nil {
		a.strA = a.poolA.bytes()
	}
	if a.poolW != nil && a.strW == nil {
		a.strW = a.poolW.bytes()
	}
	return func() { a.strA, a.strW = previousA, previousW }
}

func Open(path string) (*Archive, error) {
	return LoadArchive(Options{Path: path})
}

func OpenBytes(data []byte) (*Archive, error) {
	if len(data) == 0 {
		return nil, fmt.Errorf("%w: empty pvf data", ErrInvalidArchive)
	}
	copied := append([]byte(nil), data...)
	sum := sha256.Sum256(copied)
	return OpenArchive(&Bundle{
		snapshot: Snapshot{
			Size:     int64(len(copied)),
			Checksum: hex.EncodeToString(sum[:]),
			LoadedAt: time.Now().UTC(),
		},
		data: copied,
	})
}

func LoadArchive(options Options) (*Archive, error) {
	bundle, err := Load(options)
	if err != nil {
		return nil, err
	}
	archive, err := OpenArchive(bundle)
	if err != nil {
		return nil, err
	}
	return archive, nil
}

func OpenArchive(bundle *Bundle) (*Archive, error) {
	if bundle == nil || len(bundle.data) == 0 {
		return nil, fmt.Errorf("%w: empty pvf data", ErrInvalidArchive)
	}
	archive := &Archive{
		snapshot:     bundle.snapshot,
		data:         bundle.data,
		pathIdx:      make(map[string]int),
		compactIndex: bundle.compactIndex,
		source:       bundle.source,
	}
	if err := archive.parse(); err != nil {
		return nil, err
	}
	if archive.compactIndex {
		var err error
		archive.poolA, err = packPool(archive.strA)
		if err != nil {
			return nil, err
		}
		archive.poolW, err = packPool(archive.strW)
		if err != nil {
			return nil, err
		}
		archive.strA, archive.strW = nil, nil
		if archive.source != nil {
			archive.data = nil
		}
	}
	return archive, nil
}

func (a *Archive) Snapshot() ArchiveSnapshot {
	if a == nil {
		return ArchiveSnapshot{}
	}
	cachedChunks := 0
	a.chunks.Range(func(_, _ any) bool {
		cachedChunks++
		return true
	})
	cachedTexts := 0
	a.texts.Range(func(_, _ any) bool {
		cachedTexts++
		return true
	})
	return ArchiveSnapshot{
		Format:       a.format,
		Path:         a.snapshot.Path,
		Size:         a.snapshot.Size,
		Checksum:     a.snapshot.Checksum,
		LoadedAt:     a.snapshot.LoadedAt.Format(rfc3339Nano),
		FileCount:    len(a.items),
		GroupCount:   len(a.groups),
		CachedChunks: cachedChunks,
		CachedTexts:  cachedTexts,
	}
}

// Format 返回当前 PVF 归档格式，供 smoke 报告和兼容排查使用。
func (a *Archive) Format() ArchiveFormat {
	if a == nil {
		return ""
	}
	return a.format
}

func (a *Archive) Files() []File {
	if a == nil || len(a.items) == 0 {
		return nil
	}
	out := make([]File, len(a.items))
	for i := range out {
		out[i] = a.fileAt(i)
	}
	return out
}

func (a *Archive) FileCount() int {
	if a == nil {
		return 0
	}
	return len(a.items)
}

// AllFiles 逐条展开目录，扫描归档时不分配完整文件列表副本。
func (a *Archive) AllFiles() iter.Seq[File] {
	return func(yield func(File) bool) {
		if a == nil {
			return
		}
		for idx := range a.items {
			if !yield(a.fileAt(idx)) {
				return
			}
		}
	}
}

// 紧凑模式只在调用方实际使用时展开元数据，不常驻数百万条重复路径。
func (a *Archive) fileAt(idx int) File {
	if !a.compactIndex {
		return a.files[idx]
	}
	item := a.items[idx]
	name, dir := a.resolveString(int(item.nameOffset)), a.resolveString(int(item.pathOffset))
	return File{Index: idx, Path: dir, Name: name, ArchivePath: joinArchivePath(dir, name), DataType: int(item.dataType), Size: int(item.dataSize)}
}

func (a *Archive) fileIndex(relativePath string) (int, bool) {
	key := pathKey(relativePath)
	if !a.compactIndex {
		idx, ok := a.pathIdx[key]
		return idx, ok
	}
	hash := maphash.String(a.pathSeed, key)
	p := a.compactPaths
	start := sort.Search(len(p.hashes), func(i int) bool { return p.hashes[i] >= hash })
	for i := start; i < len(p.hashes) && p.hashes[i] == hash; i++ {
		idx := int(p.indices[i])
		if pathKey(a.fileAt(idx).ArchivePath) == key {
			return idx, true
		}
	}
	return 0, false
}

func (a *Archive) CanReadFileData() bool {
	if a == nil {
		return false
	}
	return a.format == FormatNKPI || a.format == FormatProtectedNKPI || a.format == FormatDFO20260901
}

func (a *Archive) FindFile(relativePath string) (File, bool) {
	if a == nil {
		return File{}, false
	}
	idx, ok := a.fileIndex(relativePath)
	if !ok {
		return File{}, false
	}
	return a.fileAt(idx), true
}

func (a *Archive) FindFileIndex(relativePath string) int {
	if a == nil {
		return -1
	}
	idx, ok := a.fileIndex(relativePath)
	if !ok {
		return -1
	}
	return idx
}

// ReadOrder 返回输入路径的扫描顺序，连续读取同一压缩块，避免有界缓存反复解压。
// 仅改变扫描顺序，不改变路径解析或首条命中语义。
func (a *Archive) ReadOrder(paths []string) []int {
	indices, order := make([]int, len(paths)), make([]int, len(paths))
	for i, path := range paths {
		indices[i], order[i] = a.FindFileIndex(path), i
	}
	sort.SliceStable(order, func(i, j int) bool {
		x, y := indices[order[i]], indices[order[j]]
		if x < 0 || y < 0 {
			return x < y
		}
		xi, yi := a.items[x], a.items[y]
		if xi.chunkIndex != yi.chunkIndex {
			return xi.chunkIndex < yi.chunkIndex
		}
		return xi.dataOffset < yi.dataOffset
	})
	return order
}

func (a *Archive) ReadText(relativePath string) (string, error) {
	if a == nil {
		return "", fmt.Errorf("%w: archive is nil", ErrInvalidArchive)
	}
	idx, ok := a.fileIndex(relativePath)
	if !ok {
		return "", fmt.Errorf("%w: %s", ErrFileNotFound, relativePath)
	}
	return a.readTextIndex(idx)
}

func (a *Archive) ReadRaw(relativePath string) ([]byte, error) {
	if a == nil {
		return nil, fmt.Errorf("%w: archive is nil", ErrInvalidArchive)
	}
	idx, ok := a.fileIndex(relativePath)
	if !ok {
		return nil, fmt.Errorf("%w: %s", ErrFileNotFound, relativePath)
	}
	return a.readRawIndex(idx)
}

// ResolveString exposes one script token's string-pool value. PVF type-1
// scripts store labels and quoted values as encoded offsets into the archive's
// shared ANSI/UTF-16 pools; callers must keep the encoded offset unchanged
// unless they rebuild every referring script token.
func (a *Archive) ResolveString(magicOffset int) string {
	if a == nil {
		return ""
	}
	return a.resolveString(magicOffset)
}

func (a *Archive) FileText(idx int) (string, error) {
	if a == nil {
		return "", fmt.Errorf("%w: archive is nil", ErrInvalidArchive)
	}
	return a.readTextIndex(idx)
}

func (a *Archive) FileRaw(idx int) ([]byte, error) {
	if a == nil {
		return nil, fmt.Errorf("%w: archive is nil", ErrInvalidArchive)
	}
	return a.readRawIndex(idx)
}

func (a *Archive) PreloadAll() (PreloadResult, error) {
	if a == nil {
		return PreloadResult{}, fmt.Errorf("%w: archive is nil", ErrInvalidArchive)
	}
	result := PreloadResult{Groups: len(a.groups)}
	for idx := range a.groups {
		if _, err := a.chunk(idx); err != nil {
			return result, err
		}
		result.Cached++
	}
	return result, nil
}

func (a *Archive) Bytes() []byte {
	if a == nil {
		return nil
	}
	out, _ := a.archiveBytes(0, int(a.snapshot.Size))
	return out
}

func (a *Archive) Reader() *bytes.Reader {
	if a == nil {
		return bytes.NewReader(nil)
	}
	return bytes.NewReader(a.Bytes())
}
