package catalog

import (
	"dnflocal/internal/pvf"
	"fmt"
	"sync"
)

// PVFEquipmentLookup is a read-only fallback for equipment templates that are
// absent from gameplay.json / shops.json / cerashop.json. It only reads the
// item's intrinsic fields (Kind, Durability, MinimumLevel); stackability is
// always false because the identifier comes from list/equipment.lst.
type PVFEquipmentLookup struct {
	archive *pvf.Archive
	paths   map[uint32]string

	mu    sync.Mutex
	cache map[uint32]pvfEquipmentCacheEntry
}

type pvfEquipmentCacheEntry struct {
	item Item
	ok   bool
	done bool
}

func NewPVFEquipmentLookup(archive *pvf.Archive) (*PVFEquipmentLookup, error) {
	if archive == nil {
		return nil, fmt.Errorf("PVF equipment lookup: nil archive")
	}
	raw, err := archive.Tokens("list/equipment.lst")
	if err != nil {
		return nil, fmt.Errorf("PVF equipment lookup: read list/equipment.lst: %w", err)
	}
	paths, err := IndexedPaths(raw)
	if err != nil {
		return nil, fmt.Errorf("PVF equipment lookup: index list/equipment.lst: %w", err)
	}
	return &PVFEquipmentLookup{archive: archive, paths: paths, cache: map[uint32]pvfEquipmentCacheEntry{}}, nil
}

// Item returns the intrinsic definition of an equipment template from the PVF.
// Unknown IDs and malformed source scripts are misses; the caller keeps the
// original "absent from source catalog" refusal instead of inventing defaults.
func (l *PVFEquipmentLookup) Item(template uint32) (Item, bool) {
	if l == nil {
		return Item{}, false
	}
	l.mu.Lock()
	if entry, ok := l.cache[template]; ok && entry.done {
		l.mu.Unlock()
		return entry.item, entry.ok
	}
	l.mu.Unlock()

	item, ok := l.read(template)

	l.mu.Lock()
	l.cache[template] = pvfEquipmentCacheEntry{item: item, ok: ok, done: true}
	l.mu.Unlock()
	return item, ok
}

func (l *PVFEquipmentLookup) read(template uint32) (Item, bool) {
	path, exists := l.paths[template]
	if !exists || path == "" {
		return Item{}, false
	}
	script, err := ReadScript(l.archive, path)
	if err != nil {
		return Item{}, false
	}
	kindTokens := section(script.Cells, "[equipment type]")
	if len(kindTokens) == 0 || kindTokens[0].Type != 6 || kindTokens[0].Text == "" {
		return Item{}, false
	}
	item := Item{ID: template, Source: script, Kind: kindTokens[0].Text}
	if durabilityTokens := section(script.Cells, "[durability]"); len(durabilityTokens) > 0 {
		value, err := amplTokenInt(durabilityTokens[0])
		if err != nil || value < 0 || value > 65535 {
			return Item{}, false
		}
		item.Durability = uint16(value)
	}
	if levelTokens := section(script.Cells, "[minimum level]"); len(levelTokens) > 0 {
		value, err := amplTokenInt(levelTokens[0])
		if err != nil || value < 0 || value > 1<<31-1 {
			return Item{}, false
		}
		item.MinimumLevel = int32(value)
	}
	return item, true
}
