package pvf

import (
	"fmt"
	"math"
	"strings"
)

// Token preserves the native five-byte cell. Unknown types keep their raw
// value; consumers must not silently treat them as numeric gameplay data.
type Token struct {
	Type      byte    `json:"type"`
	Value     int32   `json:"value"`
	Text      string  `json:"text,omitempty"`
	Reference string  `json:"reference,omitempty"`
	Number    float32 `json:"number,omitempty"`
}

// SectionReader 在串行扫描中复用标签解码，只展开所需段落的值。
// 所有段落边界仍保留，调用方沿用原有的重复标签和未知类型处理规则。
type SectionReader struct {
	archive *Archive
	labels  map[string]bool
	tags    map[int32]string
}

func NewSectionReader(a *Archive, labels ...string) *SectionReader {
	r := &SectionReader{archive: a, labels: map[string]bool{}, tags: map[int32]string{}}
	for _, label := range labels {
		r.labels[label] = true
	}
	return r
}

func (r *SectionReader) Tokens(path string) ([]Token, error) {
	a := r.archive
	idx := a.FindFileIndex(path)
	if idx < 0 {
		return nil, fmt.Errorf("%w: %s", ErrFileNotFound, path)
	}
	if a.items[idx].dataType != 1 {
		return nil, fmt.Errorf("资源 %s 不是脚本", path)
	}
	raw, err := a.readRawIndex(idx)
	if err != nil {
		return nil, err
	}
	if len(raw)%5 != 0 {
		return nil, fmt.Errorf("%w: 脚本单元不完整", ErrInvalidArchive)
	}
	var result []Token
	active := false
	for off := 0; off < len(raw); off += 5 {
		t := Token{Type: raw[off], Value: int32(readInt32(raw[off+1 : off+5]))}
		if t.Type == 3 {
			var ok bool
			t.Text, ok = r.tags[t.Value]
			if !ok {
				t.Text = a.resolveString(int(t.Value))
				r.tags[t.Value] = t.Text
			}
			if strings.HasPrefix(t.Text, "[") {
				active = r.labels[t.Text]
			}
			result = append(result, t)
			continue
		}
		if !active {
			continue
		}
		switch t.Type {
		case 2:
			t.Number = math.Float32frombits(uint32(t.Value))
		case 6:
			t.Text = a.resolveString(int(t.Value))
		case 8:
			t.Reference = a.resolveString(int(t.Value))
		}
		result = append(result, t)
	}
	return result, nil
}

func (a *Archive) Tokens(path string) ([]Token, error) {
	f, ok := a.FindFile(path)
	if !ok {
		return nil, fmt.Errorf("%w: %s", ErrFileNotFound, path)
	}
	if f.DataType != 1 {
		return nil, fmt.Errorf("entry %s is not a script", path)
	}
	raw, err := a.ReadRaw(path)
	if err != nil {
		return nil, err
	}
	if len(raw)%5 != 0 {
		return nil, fmt.Errorf("%w: incomplete script cell", ErrInvalidArchive)
	}
	result := make([]Token, 0, len(raw)/5)
	for off := 0; off < len(raw); off += 5 {
		t := Token{Type: raw[off], Value: int32(readInt32(raw[off+1 : off+5]))}
		switch t.Type {
		case 2:
			t.Number = math.Float32frombits(uint32(t.Value))
		case 3, 6:
			t.Text = a.resolveString(int(t.Value))
		case 8:
			// Keep localization keys distinct from translated display text.
			t.Reference = a.resolveString(int(t.Value))
		}
		result = append(result, t)
	}
	return result, nil
}
