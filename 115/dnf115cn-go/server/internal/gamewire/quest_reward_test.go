package gamewire

import (
	"dnflocal/internal/characters"
	"encoding/binary"
	"testing"
)

func TestQuestFinishedCarriesCommittedInsertedRows(t *testing.T) {
	items := []characters.Item{{Slot: 9, Template: 20002}, {Slot: 10, Template: 24002}, {Slot: 11, Template: 22002}}
	b := QuestFinished(3146, 3500, items...)
	if len(b) != 68 || binary.LittleEndian.Uint16(b[1:]) != 3146 || binary.LittleEndian.Uint32(b[4:]) != 3500 || b[10] != 3 {
		t.Fatalf("quest reward header=%x", b)
	}
	for i, item := range items {
		o := 11 + i*19
		if binary.LittleEndian.Uint16(b[o:]) != item.Slot || binary.LittleEndian.Uint32(b[o+2:]) != item.Template || binary.LittleEndian.Uint32(b[o+6:]) != 1 {
			t.Fatalf("quest item %d=%x", i, b[o:o+19])
		}
	}
}
