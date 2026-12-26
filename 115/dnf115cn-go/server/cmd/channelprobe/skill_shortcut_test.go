package main

import "testing"

func TestCurrentCNSkillShortcutRows(t *testing.T) {
	want := []uint16{0, 1, 2, 3, 4, 5, 198, 199, 200, 201, 202, 203}
	got := skillShortcutSlots()
	if len(got) != len(want) {
		t.Fatalf("shortcut count=%d", len(got))
	}
	for index, slot := range want {
		if got[index] != slot || !isSkillShortcutSlot(slot) {
			t.Fatalf("shortcut[%d]=%d want=%d", index, got[index], slot)
		}
	}
	for _, slot := range []uint16{6, 7, 54, 150, 197, 204} {
		if isSkillShortcutSlot(slot) {
			t.Fatalf("grouped skill-tree slot %d treated as shortcut", slot)
		}
	}
}
