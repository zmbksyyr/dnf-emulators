package modkit

import (
	"crypto/sha256"
	"encoding/hex"
	"fmt"
	"io"
	"os"
	"sort"
)

// 本文件实现 **NPK 条目级差分**：比较两个 NPK，找出"哪些条目变了"。
//
// # 为什么需要它
//
// 资源层的整份替换（npk.replace）要求 mod 包里带**整份** NPK。第四次更新整合版里
// `sprite_interface.NPK` 是 531 MB、`Script.pvf` 是 832 MB —— 整份替换不现实
// （mod 包 531 MB + modkit 给原件留的整份备份，磁盘代价是原件的好几倍）。
//
// 条目级覆盖（npk.entries）只要求包内带**变化的那些 img 条目的原始压缩载荷**，
// 但它的清单要写 `{archive, entry, source, sha256, size}` —— 也就是"哪些条目变了"。
// 这份清单必须由工具算出来，靠人眼比对 531 MB 的归档是不可能的。
//
// # 与写回口径的关系
//
// 条目级覆盖的 `source` 是**归档里那份原始压缩载荷**（zlib 流），不是解压后的 .img：
// `applyNPKEntry` 把包内字节直接喂给 `replaceNPKEntry`，而后者按 npk.go 的注释
// "解出全部条目的原始压缩字节（逐字节保留，不重新压缩）"。所以这里取出的也是**原始压缩载荷**，
// 与写回口径同源，不引入任何重压缩差异。

// NPKDiffStatus 是一条差异的类别。
type NPKDiffStatus string

const (
	// NPKDiffAdded：新归档有、旧归档没有的条目。
	NPKDiffAdded NPKDiffStatus = "added"
	// NPKDiffRemoved：旧归档有、新归档没有的条目。
	NPKDiffRemoved NPKDiffStatus = "removed"
	// NPKDiffChanged：两侧都有但载荷不同。
	NPKDiffChanged NPKDiffStatus = "changed"
)

// NPKEntryState 是一个条目在某一侧的载荷状态。
type NPKEntryState struct {
	Name string
	Size int64
	SHA  string
}

// NPKDiff 是一条"两侧不一样"的条目。
type NPKDiff struct {
	Name    string        `json:"name"`
	Status  NPKDiffStatus `json:"status"`
	OldSize int64         `json:"oldSize,omitempty"`
	NewSize int64         `json:"newSize,omitempty"`
	OldSHA  string        `json:"oldSha,omitempty"`
	NewSHA  string        `json:"newSha,omitempty"`
}

// NPKDiffResult 是两个 NPK 的条目级差分结果。
type NPKDiffResult struct {
	OldPath    string    `json:"oldPath"`
	NewPath    string    `json:"newPath"`
	OldEntries int       `json:"oldEntries"`
	NewEntries int       `json:"newEntries"`
	Identical  int       `json:"identical"`
	Diffs      []NPKDiff `json:"diffs"`
}

// ChangedBytes 返回"变化条目的新载荷总字节数"。
//
// 它就是条目级覆盖**必须**放进包里的那份数据量 —— 拿来跟整份 NPK 比，
// 就能直接回答"能省多少"。removed 的条目不计入（它不需要往包里放东西）。
func (r *NPKDiffResult) ChangedBytes() int64 {
	var n int64
	for _, d := range r.Diffs {
		if d.Status == NPKDiffRemoved {
			continue
		}
		n += d.NewSize
	}
	return n
}

// Counts 按类别统计条数。
func (r *NPKDiffResult) Counts() (added, removed, changed int) {
	for _, d := range r.Diffs {
		switch d.Status {
		case NPKDiffAdded:
			added++
		case NPKDiffRemoved:
			removed++
		case NPKDiffChanged:
			changed++
		}
	}
	return added, removed, changed
}

// hashNPKPayloads 读出归档里每个条目的**原始压缩载荷**并算哈希。
//
// 逐条流式读取（io.Copy 到 sha256），不把整份归档读进内存 ——
// 531 MB 的归档在 32 位寻址上就会炸，不能图省事 ReadAll。
func hashNPKPayloads(path string) (map[string]NPKEntryState, error) {
	f, err := os.Open(path)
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
		return nil, fmt.Errorf("%s：%w", path, err)
	}
	out := make(map[string]NPKEntryState, len(entries))
	for _, e := range entries {
		h := sha256.New()
		if _, err := io.Copy(h, io.NewSectionReader(f, e.Offset, e.Size)); err != nil {
			return nil, fmt.Errorf("读取 %s!%s 载荷失败：%w", path, e.Name, err)
		}
		out[e.Name] = NPKEntryState{
			Name: e.Name,
			Size: e.Size,
			SHA:  hex.EncodeToString(h.Sum(nil)),
		}
	}
	return out, nil
}

// DiffNPKArchives 比较两个 NPK 的条目级差异。
//
// 判据刻意是"**载荷逐字节**"而不是"文件大小"：同一份 img 换了压缩参数就会
// 大小相同而内容不同，反之亦然。所以两侧都按 SHA-256 比，大小只用来做快路径。
func DiffNPKArchives(oldPath, newPath string) (*NPKDiffResult, error) {
	oldSet, err := hashNPKPayloads(oldPath)
	if err != nil {
		return nil, err
	}
	newSet, err := hashNPKPayloads(newPath)
	if err != nil {
		return nil, err
	}
	res := &NPKDiffResult{
		OldPath:    oldPath,
		NewPath:    newPath,
		OldEntries: len(oldSet),
		NewEntries: len(newSet),
	}
	for name, n := range newSet {
		o, ok := oldSet[name]
		if !ok {
			res.Diffs = append(res.Diffs, NPKDiff{
				Name: name, Status: NPKDiffAdded, NewSize: n.Size, NewSHA: n.SHA,
			})
			continue
		}
		if o.Size == n.Size && o.SHA == n.SHA {
			res.Identical++
			continue
		}
		res.Diffs = append(res.Diffs, NPKDiff{
			Name: name, Status: NPKDiffChanged,
			OldSize: o.Size, NewSize: n.Size, OldSHA: o.SHA, NewSHA: n.SHA,
		})
	}
	for name, o := range oldSet {
		if _, ok := newSet[name]; !ok {
			res.Diffs = append(res.Diffs, NPKDiff{
				Name: name, Status: NPKDiffRemoved, OldSize: o.Size, OldSHA: o.SHA,
			})
		}
	}
	// 稳定排序：条目名升序，让同一对归档每次输出一致（可 diff、可入测试）。
	sort.Slice(res.Diffs, func(i, j int) bool { return res.Diffs[i].Name < res.Diffs[j].Name })
	return res, nil
}

// ReadNPKEntryPayload 读出一个条目的**原始压缩载荷**。
//
// 与条目级覆盖的写回口径同源（见本文件顶部注释）：这段字节可以直接作为
// `npk.entries` 的 source 内容落进 mod 包。
func ReadNPKEntryPayload(path, name string) ([]byte, error) {
	b, err := readNPKEntry(path, name)
	if err != nil {
		return nil, err
	}
	if b == nil {
		return nil, fmt.Errorf("%s 里没有条目 %s", path, name)
	}
	return b, nil
}
