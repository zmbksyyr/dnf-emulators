package main

import (
	"fmt"

	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
)

// equipmentMoveRecords builds the two NOTI14 slot rows after SwapEquipmentSlots.
// The swap result only carries the five position/template columns, so callers
// pass the post-swap store.Items snapshot to preserve the 212-byte growth state
// (and random options) via StoredItemRecord. Empty endpoints still use the
// remove marker record.
func equipmentMoveRecords(result characters.EquipmentSwapResult, latest []characters.Item, from, to uint16) (gamewire.ItemRecord, gamewire.ItemRecord, error) {
	find := func(id int64) (characters.Item, bool) {
		for _, item := range latest {
			if item.ID == id {
				return item, true
			}
		}
		return characters.Item{}, false
	}
	sourceRow := gamewire.EmptyItemRecord(from)
	if result.DestinationHad {
		item, ok := find(result.DestinationMoved.ID)
		if !ok {
			return gamewire.ItemRecord{}, gamewire.ItemRecord{}, fmt.Errorf("equipment move: destination item %d missing from post-swap snapshot", result.DestinationMoved.ID)
		}
		sourceRow = gamewire.StoredItemRecord(item)
	}
	item, ok := find(result.SourceMoved.ID)
	if !ok {
		return gamewire.ItemRecord{}, gamewire.ItemRecord{}, fmt.Errorf("equipment move: source item %d missing from post-swap snapshot", result.SourceMoved.ID)
	}
	return sourceRow, gamewire.StoredItemRecord(item), nil
}
