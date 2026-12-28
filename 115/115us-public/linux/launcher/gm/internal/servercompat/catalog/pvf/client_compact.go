package pvf

import (
	"crypto/sha256"
	"encoding/binary"
	"encoding/hex"
	"fmt"
	"os"
	"time"
)

// 当前格式只加载目录和字符串区，正文按原始文件随机读取。
// 旧格式交给原加载器，客户端外层解密仍使用同一套密钥与区段规则。
func loadCompactClient(options Options, executable, keyFile string) (*Archive, bool, error) {
	f, err := os.Open(options.Path)
	if err != nil {
		return nil, true, err
	}
	retained := false
	defer func() {
		if !retained {
			f.Close()
		}
	}()
	info, err := f.Stat()
	if err != nil {
		return nil, true, err
	}
	limit := options.MaxBytes
	if limit == 0 {
		limit = DefaultMaxBytes
	}
	if !info.Mode().IsRegular() || info.Size() < headerSize || info.Size() > limit {
		return nil, true, fmt.Errorf("PVF 大小或文件类型无效")
	}
	source := &archiveSource{file: f, info: info, prefixes: make(map[int][]byte)}
	header, err := source.read(0, headerSize)
	if err != nil {
		return nil, true, err
	}
	plain := append([]byte(nil), header...)
	decryptProtected("iNfO", plain)
	if binary.LittleEndian.Uint32(plain) != magicSignature {
		old := append([]byte(nil), header...)
		decryptGuard(old)
		decrypt("HeaD", old)
		if binary.LittleEndian.Uint32(old) == magicSignature {
			return nil, false, nil
		}
		old = append([]byte(nil), header...)
		decryptProtected("hEAd", old)
		if binary.LittleEndian.Uint32(old) == magicSignature {
			return nil, false, nil
		}
		keys, err := clientSegmentKeys(executable, keyFile)
		if err != nil {
			return nil, true, err
		}
		for i, key := range keys {
			start := i * 0xa00000
			if int64(start) >= info.Size() {
				break
			}
			prefix, err := source.read(start, 0x2800)
			if err != nil {
				return nil, true, err
			}
			if err = clientCBC(key, prefix); err != nil {
				return nil, true, err
			}
			source.prefixes[i] = prefix
		}
		header, err = source.read(0, headerSize)
		if err != nil {
			return nil, true, err
		}
		plain = append([]byte(nil), header...)
		decryptProtected("iNfO", plain)
		if binary.LittleEndian.Uint32(plain) != magicSignature {
			return nil, true, fmt.Errorf("客户端资源解密校验失败，请检查文件是否配套")
		}
	}
	h := parseHeaderSizes(plain)
	if err := validateHeader(h); err != nil {
		return nil, true, err
	}
	tableSize, err := checkedMul(h.fileCount, fileItemSize)
	if err != nil {
		return nil, true, err
	}
	groupSize, err := checkedMul(h.groupCount, groupItemSize)
	if err != nil {
		return nil, true, err
	}
	metadataSize := int64(headerSize) + int64(tableSize) + int64(h.hashSize) + int64(h.nameSize) + int64(groupSize)
	if metadataSize > info.Size() || metadataSize+int64(h.bodySize) != info.Size() {
		return nil, true, fmt.Errorf("PVF 元数据边界无效")
	}
	metadata, err := source.read(0, int(metadataSize))
	if err != nil {
		return nil, true, err
	}
	hash := sha256.New()
	for start := 0; int64(start) < info.Size(); {
		size := int(min(int64(4<<20), info.Size()-int64(start)))
		block, err := source.read(start, size)
		if err != nil {
			return nil, true, err
		}
		hash.Write(block)
		start += size
	}
	a, err := OpenArchive(&Bundle{snapshot: Snapshot{Path: options.Path, Size: info.Size(), Checksum: hex.EncodeToString(hash.Sum(nil)), LoadedAt: time.Now().UTC()}, data: metadata, compactIndex: true, source: source})
	if err != nil {
		return nil, true, err
	}
	retained = true
	return a, true, nil
}
