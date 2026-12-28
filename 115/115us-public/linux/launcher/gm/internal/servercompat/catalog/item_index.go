package catalog

import (
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
	"fmt"
	"log"
	"path"
	"sort"
	"strings"
	"sync"
	"time"
)

type ItemIndexEntry struct {
	ID                        uint32
	Path, Kind, StackableType string
	StackLimit                uint32
}

// ItemIndex 共享当前归档，物品元数据按需解析并缓存。
type ItemIndex struct {
	Source     pvf.ArchiveSnapshot
	Items      map[uint32]ItemIndexEntry
	archive    *pvf.Archive
	mu         sync.Mutex
	stackables map[uint32]stackableMetadata
	reader     *pvf.SectionReader
}

type stackableMetadata struct {
	typ      string
	limit    uint32
	period   uint32
	readable bool
}

func ImportItemIndex(a *pvf.Archive) (*ItemIndex, error) {
	idx := &ItemIndex{Source: a.Snapshot(), Items: map[uint32]ItemIndexEntry{}, archive: a, stackables: map[uint32]stackableMetadata{}}
	idx.reader = pvf.NewSectionReader(a, "[stackable type]", "[stack limit]", "[usable period]")
	for _, kind := range []string{"equipment", "stackable"} {
		s, err := ResolveScript(a, "list/"+kind+".lst")
		if err != nil {
			return nil, err
		}
		rows, err := ParseIndex(s.Cells)
		if err != nil {
			return nil, err
		}
		for _, row := range rows {
			if row.ID == 0 {
				continue
			}
			name := strings.ToLower(row.Path)
			if !strings.HasPrefix(name, kind+"/") {
				name = path.Join(kind, name)
			}
			itemKind := kind
			if kind == "equipment" && (strings.Contains(name, "/avatar/") || strings.Contains(name, "/at_avatar/")) {
				itemKind = "avatar"
			}
			if _, exists := idx.Items[row.ID]; exists {
				continue
			}
			idx.Items[row.ID] = ItemIndexEntry{ID: row.ID, Path: name, Kind: itemKind}
		}
	}
	if len(idx.Items) == 0 {
		return nil, fmt.Errorf("当前 PVF 物品索引为空")
	}
	return idx, nil
}

func (idx *ItemIndex) StackableInfo(id uint32) (string, uint32, bool) {
	idx.mu.Lock()
	defer idx.mu.Unlock()
	entry, ok := idx.Items[id]
	if !ok || entry.Kind != "stackable" {
		return "", 0, false
	}
	if meta, cached := idx.stackables[id]; cached {
		return meta.typ, meta.limit, meta.readable
	}
	name := entry.Path
	if idx.archive.FindFileIndex(name) < 0 {
		name = path.Join(path.Dir(name), "(r)"+path.Base(name))
	}
	cells, err := idx.reader.Tokens(name)
	if err != nil {
		idx.stackables[id] = stackableMetadata{}
		return "", 0, false
	}
	typeCells := sectionCells(cells, "[stackable type]")
	if len(typeCells) > 0 && typeCells[0].Type == 6 {
		entry.StackableType = typeCells[0].Text
	}
	if limit, ok := lootInt(cells, "[stack limit]"); ok && limit >= 0 {
		entry.StackLimit = uint32(limit)
	}
	meta := stackableMetadata{typ: entry.StackableType, limit: entry.StackLimit, readable: true}
	for i := 0; i+1 < len(cells); i++ {
		if cells[i].Type == 3 && cells[i].Text == "[usable period]" && cells[i+1].Type == 0 {
			if days := cells[i+1].Value; days > 0 && days <= 24855 {
				meta.period = uint32(days) * 86400
			}
		}
	}
	idx.stackables[id] = meta
	return entry.StackableType, entry.StackLimit, true
}

// StackablePeriod 复用类型、上限读取时提取的相对期限，不再重复扫描全量脚本。
func (idx *ItemIndex) StackablePeriod(id uint32) uint32 {
	idx.StackableInfo(id)
	idx.mu.Lock()
	defer idx.mu.Unlock()
	return idx.stackables[id].period
}

func (idx *ItemIndex) StackableIDs() []uint32 {
	var ids []uint32
	for id, entry := range idx.Items {
		if entry.Kind == "stackable" {
			ids = append(ids, id)
		}
	}
	sort.Slice(ids, func(i, j int) bool { return ids[i] < ids[j] })
	return ids
}

func (c *LootCatalog) SupplementStackablesFromIndex(idx *ItemIndex) error {
	if c.Source.Checksum != idx.Source.Checksum {
		return fmt.Errorf("物品索引与掉落目录不同源")
	}
	if c.Items == nil {
		c.Items = map[uint32]LootItem{}
	}
	unreadable := 0
	ids := idx.StackableIDs()
	paths := make([]string, len(ids))
	for i, id := range ids {
		paths[i] = idx.Items[id].Path
	}
	started, reported := time.Now(), time.Now()
	for n, position := range idx.archive.ReadOrder(paths) {
		id := ids[position]
		if time.Since(reported) >= 2*time.Second {
			log.Printf("GM_PROGRESS: 正在直读堆叠物类型与期限：%d/%d，已用 %s", n, len(ids), time.Since(started).Round(time.Second))
			reported = time.Now()
		}
		if _, exists := c.Items[id]; exists {
			continue
		}
		typ, limit, ok := idx.StackableInfo(id)
		if !ok {
			unreadable++
			continue
		}
		entry := idx.Items[id]
		c.Items[id] = LootItem{ID: id, Kind: "stackable", StackableType: typ, StackLimit: limit, Script: ScriptRecord{Path: entry.Path}}
	}
	if unreadable > 0 {
		log.Printf("PVF 物品索引：跳过 %d 个不可读堆叠物脚本", unreadable)
	}
	return nil
}
