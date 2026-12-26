package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"fmt"
)

// checkEquipmentSlotFit keeps the existing wear/remove slot rules in one
// testable place. wearing means space 0 -> space 3 (target slot must match);
// removing means space 3 -> space 0 (source slot must match).
func checkEquipmentSlotFit(item catalog.Item, wearing bool, sourceSlot, targetSlot uint16) error {
	body, known := characters.BodySlots[item.Kind]
	if item.Stackable || !known || (wearing && targetSlot != body) || (!wearing && sourceSlot != body) {
		return fmt.Errorf("source item does not fit body slot")
	}
	return nil
}
