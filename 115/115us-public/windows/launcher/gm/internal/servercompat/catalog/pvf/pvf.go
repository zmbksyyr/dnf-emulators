// Package pvf 提供 DNF 类 PVF 资源的启动期内存加载能力。
//
// 框架只负责把 PVF 文件作为不可变资源装入内存并暴露元信息，不在平台层解释
// DNF 玩法字段；解析、索引和业务校验应放在游戏项目层。
package pvf

import (
	"bytes"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
	"io"
	"os"
	"strings"
	"time"
)

const DefaultMaxBytes int64 = 512 * 1024 * 1024
const rfc3339Nano = time.RFC3339Nano

var (
	ErrPathRequired = errors.New("pvf path is required")
	ErrTooLarge     = errors.New("pvf exceeds max bytes")
)

type Options struct {
	Path     string
	MaxBytes int64
	// CompactIndex 按需展开文件路径，适用于只读 GM 查询。
	CompactIndex bool
}

type Snapshot struct {
	Path     string    `json:"path"`
	Size     int64     `json:"size"`
	Checksum string    `json:"checksum"`
	LoadedAt time.Time `json:"loaded_at"`
}

type Bundle struct {
	snapshot     Snapshot
	data         []byte
	compactIndex bool
	source       *archiveSource
}

func Load(options Options) (*Bundle, error) {
	options.Path = strings.TrimSpace(options.Path)
	if options.Path == "" {
		return nil, ErrPathRequired
	}
	maxBytes := options.MaxBytes
	if maxBytes == 0 {
		maxBytes = DefaultMaxBytes
	}
	if maxBytes < 0 {
		return nil, fmt.Errorf("pvf max bytes must be positive")
	}
	info, err := os.Stat(options.Path)
	if err != nil {
		return nil, fmt.Errorf("stat pvf %q: %w", options.Path, err)
	}
	if !info.Mode().IsRegular() {
		return nil, fmt.Errorf("pvf path %q is not a regular file", options.Path)
	}
	if info.Size() > maxBytes {
		return nil, fmt.Errorf("%w: got %d want <= %d", ErrTooLarge, info.Size(), maxBytes)
	}
	var data []byte
	var source *archiveSource
	if options.CompactIndex {
		f, e := os.Open(options.Path)
		if e != nil {
			return nil, e
		}
		info, e = f.Stat()
		if e != nil || info.Size() > maxBytes {
			f.Close()
			return nil, fmt.Errorf("PVF 大小发生变化或无法读取")
		}
		data = make([]byte, int(info.Size()))
		_, err = io.ReadFull(f, data)
		if err != nil {
			f.Close()
			return nil, err
		}
		source = &archiveSource{file: f, info: info, prefixes: make(map[int][]byte)}
	} else {
		data, err = os.ReadFile(options.Path)
	}
	if err != nil {
		return nil, fmt.Errorf("read pvf %q: %w", options.Path, err)
	}
	if int64(len(data)) > maxBytes {
		return nil, fmt.Errorf("%w: got %d want <= %d", ErrTooLarge, len(data), maxBytes)
	}
	sum := sha256.Sum256(data)
	return &Bundle{
		snapshot: Snapshot{
			Path:     options.Path,
			Size:     int64(len(data)),
			Checksum: hex.EncodeToString(sum[:]),
			LoadedAt: time.Now().UTC(),
		},
		data:         data,
		compactIndex: options.CompactIndex,
		source:       source,
	}, nil
}

func (b *Bundle) Snapshot() Snapshot {
	if b == nil {
		return Snapshot{}
	}
	return b.snapshot
}

func (b *Bundle) Bytes() []byte {
	if b == nil {
		return nil
	}
	out := make([]byte, len(b.data))
	copy(out, b.data)
	return out
}

func (b *Bundle) Reader() *bytes.Reader {
	if b == nil {
		return bytes.NewReader(nil)
	}
	return bytes.NewReader(b.data)
}
