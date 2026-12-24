package main

import (
	"bytes"
	"dfolan/internal/character"
	"dfolan/internal/database"
	"testing"
)

func TestBuffEnhancementInventoryRebindFollowsFinalObjects(t *testing.T) {
	w := &worldSession{characters: &character.Service{}, role: database.Character{ID: 1, State: []byte(`{"buff_enhancement":{"version":1,"skill":306}}`)}}
	plan := []outboundPacket{{"move_ack", 1, 19, nil}, {"bag", 0, 13, nil}, {"personal_vault", 0, 13, nil}, {"appearance", 0, 2, nil}, {"worn", 0, 14, nil}}
	got, err := appendBuffEnhancementAfterInventory(plan, w, 0, 2)
	if err != nil || len(got) != len(plan)+1 {
		t.Fatal("missing inventory rebind", err)
	}
	last := got[len(got)-1]
	if last.ID != 1361 || last.Kind != 0 || !bytes.Equal(last.Payload, []byte{0x32, 1, 0}) {
		t.Fatalf("incorrect final restore: %+v", last)
	}
	got, err = appendBuffEnhancementAfterInventory(nil, w, 45)
	if err != nil || len(got) != 0 {
		t.Fatal("uncommitted operation restored registration")
	}
	got, err = appendBuffEnhancementAfterInventory(plan, w, 0, 3)
	if err != nil || len(got) != len(plan) {
		t.Fatal("unrelated worn move added a buff replay")
	}
}
