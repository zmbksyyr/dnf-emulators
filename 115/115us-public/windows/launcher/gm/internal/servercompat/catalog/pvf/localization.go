package pvf

import (
	"bufio"
	"bytes"
	"crypto/sha256"
	"encoding/binary"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"strings"
	"unicode/utf16"
)

var ErrLocalizationSourceMismatch = errors.New("汉化词典与英文原版 PVF 不匹配")

type localizedText struct {
	Source  string
	Target  string
	Missing bool
}

// LoadLocalization 在发布只读归档前调用；仅覆盖文本表，不改原始字节或脚本令牌。
// 兼容游戏补丁的 DFOLOC01/DFOLOC02 格式，源文件哈希及已有条目的原文必须一致。
func (a *Archive) LoadLocalization(dictionary, sourcePath string) error {
	f, err := os.Open(dictionary)
	if err != nil {
		return err
	}
	defer f.Close()
	r := bufio.NewReader(io.LimitReader(f, 1<<30))
	header := make([]byte, 40)
	if _, err = io.ReadFull(r, header); err != nil || (string(header[:8]) != "DFOLOC01" && string(header[:8]) != "DFOLOC02") {
		return fmt.Errorf("汉化词典头无效")
	}
	version2 := string(header[:8]) == "DFOLOC02"
	source, err := os.Open(sourcePath)
	if err != nil {
		return err
	}
	h := sha256.New()
	_, err = io.Copy(h, source)
	source.Close()
	if err != nil {
		return err
	}
	if !bytes.Equal(h.Sum(nil), header[8:]) {
		return ErrLocalizationSourceMismatch
	}
	readNumber := func() (uint32, error) {
		var n uint32
		err := binary.Read(r, binary.LittleEndian, &n)
		return n, err
	}
	readText := func() (string, error) {
		n, err := readNumber()
		if err != nil || n > 1<<20 {
			return "", fmt.Errorf("汉化词典字段长度无效")
		}
		b := make([]byte, int(n)*2)
		if _, err = io.ReadFull(r, b); err != nil {
			return "", err
		}
		u := make([]uint16, n)
		for i := range u {
			u[i] = binary.LittleEndian.Uint16(b[i*2:])
			if u[i] == 0 {
				return "", fmt.Errorf("汉化词典含空字符")
			}
		}
		for i := 0; i < len(u); i++ {
			if u[i] >= 0xd800 && u[i] <= 0xdbff {
				i++
				if i == len(u) || u[i] < 0xdc00 || u[i] > 0xdfff {
					return "", fmt.Errorf("汉化词典 UTF-16 无效")
				}
			} else if u[i] >= 0xdc00 && u[i] <= 0xdfff {
				return "", fmt.Errorf("汉化词典 UTF-16 无效")
			}
		}
		return string(utf16.Decode(u)), nil
	}
	n, err := readNumber()
	if err != nil || n > 4096 {
		return fmt.Errorf("汉化词典域数量无效")
	}
	domains := make(map[uint32]string, n)
	paths := make(map[string]bool, n)
	for range n {
		id, e := readNumber()
		if e != nil || id > 0x7fffffff {
			return fmt.Errorf("汉化词典域编号无效")
		}
		path, e := readText()
		if e != nil || !strings.HasPrefix(path, "string/") || !strings.HasSuffix(path, ".uv.str") || strings.Contains(path, "..") {
			return fmt.Errorf("汉化词典域路径无效")
		}
		if _, exists := domains[id]; exists || paths[path] {
			return fmt.Errorf("汉化词典域重复")
		}
		domains[id], paths[path] = path, true
	}
	n, err = readNumber()
	if err != nil || n > 5_000_000 {
		return fmt.Errorf("汉化词典记录数无效")
	}
	tables := make(map[string]map[string]localizedText)
	for range n {
		id, e := readNumber()
		path, exists := domains[id]
		if e != nil || !exists {
			return fmt.Errorf("汉化词典记录引用未知域")
		}
		key, e := readText()
		if e != nil || key == "" {
			return fmt.Errorf("汉化词典键无效")
		}
		var flags uint32
		if version2 {
			flags, e = readNumber()
			if e != nil || flags > 1 {
				return fmt.Errorf("汉化词典标志无效")
			}
		}
		source, e := readText()
		if e != nil {
			return e
		}
		target, e := readText()
		if e != nil {
			return fmt.Errorf("汉化词典译文无效")
		}
		if tables[path] == nil {
			tables[path] = make(map[string]localizedText)
		}
		if _, exists := tables[path][key]; exists {
			return fmt.Errorf("汉化词典文本键重复")
		}
		tables[path][key] = localizedText{source, target, flags == 1}
	}
	if _, err = r.ReadByte(); err != io.EOF {
		return fmt.Errorf("汉化词典尾部无效")
	}
	if a.compactIndex {
		packed := make(map[string][]byte, len(tables))
		for path, table := range tables {
			raw, err := json.Marshal(table)
			if err != nil {
				return err
			}
			packed[path], err = compressZlib(raw)
			if err != nil {
				return err
			}
			delete(tables, path)
		}
		a.localizationPacked, a.localization = packed, nil
	} else {
		a.localization, a.localizationPacked = tables, nil
	}
	a.texts.Clear()
	return nil
}

func (a *Archive) localizedTable(path, text string) (string, error) {
	table := a.localization[pathKey(path)]
	if packed := a.localizationPacked[pathKey(path)]; len(packed) > 0 {
		raw, err := zlibBytes(packed)
		if err != nil {
			return "", err
		}
		if err := json.Unmarshal(raw, &table); err != nil {
			return "", err
		}
	}
	if len(table) == 0 {
		return text, nil
	}
	lines := strings.SplitAfter(text, "\n")
	seen := map[string]bool{}
	for i, line := range lines {
		body := strings.TrimSuffix(strings.TrimSuffix(line, "\n"), "\r")
		key, value, ok := strings.Cut(strings.TrimPrefix(body, "\ufeff"), ">")
		if !ok {
			continue
		}
		entry, ok := table[key]
		seen[key] = true
		if ok && !entry.Missing && value == entry.Source {
			prefix := body[:len(body)-len(value)]
			lines[i] = prefix + entry.Target + line[len(body):]
		}
	}
	for key, entry := range table {
		if entry.Missing && !seen[key] {
			lines = append(lines, "\n"+key+">"+entry.Target+"\n")
		}
	}
	return strings.Join(lines, ""), nil
}
