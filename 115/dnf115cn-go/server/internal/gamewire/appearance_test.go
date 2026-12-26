package gamewire

import (
	"dnflocal/internal/characters"
	"encoding/binary"
	"testing"
)

func TestTownBasicContainsSameWornTemplatesAsInventory(t *testing.T) {
	base, e := UserInfoBasic(9, "666", 0, 1, 5, characters.CharacterModeOrdinary)
	if e != nil {
		t.Fatal(e)
	}
	items := []characters.Item{{Space: 3, Slot: 12, Template: 101010912}, {Space: 3, Slot: 14, Template: 400070174}, {Space: 0, Slot: 9, Template: 400320513}}
	b, e := BasicWithEquipment(base, "666", items)
	if e != nil {
		t.Fatal(e)
	}
	if len(b) != len(base)+70 || b[183] != 2 || b[184] != 12 || binary.LittleEndian.Uint32(b[185:]) != items[0].Template || binary.LittleEndian.Uint32(b[189:]) != 0 || b[219] != 14 {
		t.Fatal("worn appearance envelope mismatch")
	}
}
