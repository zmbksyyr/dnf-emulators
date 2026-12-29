package main

import (
	"dnflocal/internal/catalog"
	"testing"
)

func TestStage3AEquipmentSlotFit(t *testing.T) {
	weapon := catalog.Item{ID: 401040130, Kind: "[weapon]", Durability: 48}
	body := uint16(12)
	if err := checkEquipmentSlotFit(weapon, true, 0, body); err != nil {
		t.Fatalf("equipping weapon into slot 12 must pass: %v", err)
	}
	if err := checkEquipmentSlotFit(weapon, true, 0, body+1); err == nil {
		t.Fatal("equipping weapon into wrong body slot must still fail")
	}
	if err := checkEquipmentSlotFit(weapon, false, body, 0); err != nil {
		t.Fatalf("removing weapon from slot 12 must pass: %v", err)
	}
	if err := checkEquipmentSlotFit(weapon, false, body+1, 0); err == nil {
		t.Fatal("removing weapon from wrong body slot must still fail")
	}
	stackable := catalog.Item{ID: 401040130, Kind: "[weapon]", Stackable: true}
	if err := checkEquipmentSlotFit(stackable, true, 0, body); err == nil {
		t.Fatal("stackable item must not pass equipment fit")
	}
	if err := checkEquipmentSlotFit(catalog.Item{ID: 1, Kind: "[unknown]"}, true, 0, 1); err == nil {
		t.Fatal("unknown equipment kind must not pass equipment fit")
	}
}
