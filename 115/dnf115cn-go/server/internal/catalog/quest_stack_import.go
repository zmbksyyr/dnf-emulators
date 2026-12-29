package catalog

import (
	"dnflocal/internal/pvf"
	"fmt"
	"sort"
)

// Read actual reward tuple heads, not every number (amount/job/growth are not IDs).
func questRewardIDs(c []pvf.Token) ([]uint32, error) {
	var ids []uint32
	for i := 0; i < len(c); {
		if c[i].Type != 0 || c[i].Value < 0 {
			return nil, fmt.Errorf("unsupported reward item tuple")
		}
		id := uint32(c[i].Value)
		i++
		if i < len(c) && c[i].Type == 6 && c[i].Text == "[job]" {
			if i+3 >= len(c) || c[i+1].Type != 0 || c[i+2].Type != 0 {
				return nil, fmt.Errorf("unsupported reward job tuple")
			}
			i += 3
		}
		if i >= len(c) || c[i].Type != 0 || c[i].Value < 0 {
			return nil, fmt.Errorf("unsupported reward quantity")
		}
		if id != 0 && c[i].Value > 0 {
			ids = append(ids, id)
		}
		i++
	}
	return ids, nil
}

// questItemPaths combines the primary item index with the PVF's legacy
// expiration index. Older event item definitions stay only in
// list/stackable_expire.lst (equipment: list/equipment_expire.lst) while quest
// rewards still reference those IDs. Primary-list rows win on conflict.
func questItemPaths(a *pvf.Archive, primary, expire string) (map[uint32]string, error) {
	raw, e := a.Tokens(primary)
	if e != nil {
		return nil, e
	}
	paths, e := IndexedPaths(raw)
	if e != nil {
		return nil, e
	}
	raw, e = a.Tokens(expire)
	if e != nil {
		return nil, e
	}
	extra, e := IndexedPaths(raw)
	if e != nil {
		return nil, e
	}
	for id, path := range extra {
		if _, ok := paths[id]; !ok {
			paths[id] = path
		}
	}
	return paths, nil
}

// ImportQuestStackables supplements an existing same-PVF gameplay catalog.
// It preserves monsters, drop pools, equipment, and existing item definitions.
func (g *Gameplay) ImportQuestStackables(a *pvf.Archive, q QuestCatalog) ([]string, error) {
	if g.Source.Checksum != a.Snapshot().Checksum || q.Source.Checksum != g.Source.Checksum {
		return nil, fmt.Errorf("quest stackable source mismatch")
	}
	paths, e := questItemPaths(a, "list/stackable.lst", "list/stackable_expire.lst")
	if e != nil {
		return nil, e
	}
	pending := make([]string, 0)
	wanted := map[uint32]bool{}
	for id, d := range q.Quests {
		// The old reward calculator treats only [item] (and its equivalent
		// [none]/absent path) as an item/gold reward block. Other top-level
		// reward types own their rewards in separate business modules; they
		// must not pollute the stackable import's unresolved-item report.
		kind := section(d.Script.Cells, "[reward type]")
		if len(kind) > 0 {
			if len(kind) != 1 || kind[0].Type != 6 {
				pending = append(pending, fmt.Sprintf("quest %d: unsupported reward type shape", id))
				continue
			}
			if kind[0].Text != "[item]" && kind[0].Text != "[none]" {
				continue
			}
		}
		ids, e := questRewardIDs(d.RewardCells)
		if e != nil {
			pending = append(pending, fmt.Sprintf("quest %d: %v", id, e))
			continue
		}
		for _, item := range ids {
			wanted[item] = true
		}
	}
	for id := range wanted {
		if _, ok := g.Items[id]; ok {
			continue
		}
		path, ok := paths[id]
		if !ok {
			// Keep a concrete hand-off for definitions owned by another item
			// list instead of silently calling a partial import complete.
			pending = append(pending, fmt.Sprintf("item %d: absent from list/stackable.lst and list/stackable_expire.lst", id))
			continue
		}
		script, e := ResolveScript(a, path)
		if e != nil {
			pending = append(pending, fmt.Sprintf("item %d: %v", id, e))
			continue
		}
		kind := section(script.Cells, "[stackable type]")
		if len(kind) == 0 || kind[0].Type != 6 {
			pending = append(pending, fmt.Sprintf("item %d missing stackable type", id))
			continue
		}
		def := Item{ID: id, Source: script, Kind: kind[0].Text, Stackable: true}
		limit := section(script.Cells, "[stack limit]")
		if len(limit) > 0 {
			if len(limit) != 1 || limit[0].Type != 0 || limit[0].Value < 0 {
				pending = append(pending, fmt.Sprintf("item %d invalid stack limit", id))
				continue
			}
			def.StackLimit = uint32(limit[0].Value)
		}
		g.Items[id] = def
	}
	sort.Strings(pending)
	return pending, nil
}
