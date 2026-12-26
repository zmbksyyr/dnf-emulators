package catalog

import (
	"dnflocal/internal/pvf"
	"encoding/binary"
	"encoding/json"
	"fmt"
	"os"
	"strconv"
	"strings"
	"unicode/utf16"
)

// 当前 PVF 的冒险图鉴目录(contents/2023/adventurecollection/etc/adventurecollection.cos)。
//
// 取证:该文件不是脚本,而是 UTF-16-LE 文本(pvf.Archive.ReadRaw 读出 139904 字节,
// 首行 `[delete material item] 1`)。顶层两段:
//
//	[monster card collection] … [/monster card collection]   (type 0)
//	[equip item collection]   … [/equip item collection]     (type 1)
//
// 每段里是若干 [group]:`[index] N`、可选 `[title]`/`[description]`、
// `[need registered item index count] M`,以及 `[need item index]` 包裹的模板号列表
// (还有 `[need item compression]`、`[not convert item index]` 两个变体,列表语义相同)。
// 例:`[equip item collection]` 的 group 0 只有一件 `100261068`,正是任务 21650 发的
// 那件装备、任务 21651 要求登记的对象。
//
// 服务端用这张表把"已登记模板号"换算成"已登记组号":NOTI2425 的第二组列表(组号)
// 才是图鉴窗口与任务"登记装备"条件判断读取的那张表(0x1440C8BB0 用组号查
// 管理器 (type+0x87)*16 的 map)。
type AdventureCollection struct {
	Source pvf.ArchiveSnapshot `json:"source"`
	// Groups[type] = 该类型下每个组的模板号列表,按 [index] 升序。
	Groups map[uint32][]AdventureGroup `json:"groups"`
}

type AdventureGroup struct {
	Index     uint32   `json:"index"`
	Templates []uint32 `json:"templates"`
}

const adventureCollectionPath = "contents/2023/adventurecollection/etc/adventurecollection.cos"

func LoadAdventureCollection(path, source string) (AdventureCollection, error) {
	var c AdventureCollection
	b, e := os.ReadFile(path)
	if e != nil {
		return c, e
	}
	if e = json.Unmarshal(b, &c); e != nil {
		return c, e
	}
	if c.Source.Checksum != source || len(c.Groups) == 0 {
		return c, fmt.Errorf("adventure collection source mismatch")
	}
	return c, nil
}

// Group 找出模板号所属的图鉴组号;同一模板出现在多个组时返回编号最小的那个。
func (c AdventureCollection) Group(mode, template uint32) (uint32, bool) {
	groups, ok := c.Groups[mode]
	if !ok {
		return 0, false
	}
	best, found := uint32(0), false
	for _, group := range groups {
		for _, t := range group.Templates {
			if t == template && (!found || group.Index < best) {
				best, found = group.Index, true
			}
		}
	}
	return best, found
}

// ImportAdventureCollection 读当前 PVF 的 .cos 并解析出两段图鉴的组表。
func ImportAdventureCollection(a *pvf.Archive) (AdventureCollection, error) {
	out := AdventureCollection{Source: a.Snapshot(), Groups: map[uint32][]AdventureGroup{}}
	raw, e := a.ReadRaw(adventureCollectionPath)
	if e != nil {
		return out, e
	}
	text, e := decodeUTF16LE(raw)
	if e != nil {
		return out, e
	}
	mode := uint32(0)
	inGroups := false
	var group *AdventureGroup
	inNeed := false
	for _, line := range strings.Split(text, "\n") {
		t := strings.TrimSpace(line)
		switch {
		case t == "[monster card collection]":
			mode, inGroups = 0, true
		case t == "[/monster card collection]":
			inGroups = false
		case t == "[equip item collection]":
			mode, inGroups = 1, true
		case t == "[/equip item collection]":
			inGroups = false
		case !inGroups:
		case t == "[group]":
			group = &AdventureGroup{}
		case t == "[/group]":
			if group != nil {
				out.Groups[mode] = append(out.Groups[mode], *group)
				group = nil
			}
		case group == nil:
		case inNeed:
			if t == "[/need item index]" {
				inNeed = false
				continue
			}
			n, e := strconv.ParseUint(t, 10, 32)
			if e != nil {
				return out, fmt.Errorf("adventure collection %s: %q", adventureCollectionPath, t)
			}
			group.Templates = append(group.Templates, uint32(n))
		case t == "[need item index]":
			inNeed = true
		case strings.HasPrefix(t, "[index]"):
			n, e := strconv.ParseUint(strings.TrimSpace(strings.TrimPrefix(t, "[index]")), 10, 32)
			if e != nil {
				return out, fmt.Errorf("adventure collection %s: bad index %q", adventureCollectionPath, t)
			}
			group.Index = uint32(n)
		}
	}
	if len(out.Groups) == 0 {
		return out, fmt.Errorf("adventure collection %s holds no groups", adventureCollectionPath)
	}
	return out, nil
}

func decodeUTF16LE(raw []byte) (string, error) {
	if len(raw)%2 != 0 {
		return "", fmt.Errorf("adventure collection %d bytes is not UTF-16-LE", len(raw))
	}
	units := make([]uint16, len(raw)/2)
	for i := range units {
		units[i] = binary.LittleEndian.Uint16(raw[i*2:])
	}
	return string(utf16.Decode(units)), nil
}
