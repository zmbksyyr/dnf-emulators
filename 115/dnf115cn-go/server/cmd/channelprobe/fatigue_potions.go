package main

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"fmt"
	"time"
)

func useFatiguePotion55(s *characters.Store, role int64, p []byte, c catalog.FatiguePotions, dungeon bool) ([]entryPacket, uint16, uint16, error) {
	slot, e := gamewire.DecodeFatigueAction55(p)
	if e != nil {
		return nil, 0, 0, e
	}
	items, e := s.Items(context.Background(), role)
	if e != nil {
		return nil, 0, 0, e
	}
	var id uint32
	for _, item := range items {
		if item.Space == 0 && item.Slot == slot {
			id = item.Template
			break
		}
	}
	rule, ok := c.Items[id]
	if !ok {
		return nil, 0, 0, fmt.Errorf("item %d has no verified fatigue potion rule", id)
	}
	item, used, limit, e := s.UseFatiguePotion(context.Background(), role, slot, rule, dungeon, time.Now())
	if e != nil {
		return nil, 0, 0, e
	}
	row := gamewire.StoredItemRecord(item)
	if item.Quantity == 0 {
		row = gamewire.EmptyItemRecord(item.Slot)
	}
	// CMD507 success first consumes one native item; then absolute quantity and
	// fatigue notifications reconcile it without subtracting twice.
	return []entryPacket{
		{"fatigue_potion_used", 1, 507, gamewire.FatiguePotionUsed55(slot)},
		{"fatigue_potion_inventory", 0, 14, gamewire.ItemList(0, []gamewire.ItemRecord{row}, false)},
		{"fatigue_potion_recovered", 0, 36, gamewire.FatigueState(used, limit)},
	}, used, limit, nil
}
