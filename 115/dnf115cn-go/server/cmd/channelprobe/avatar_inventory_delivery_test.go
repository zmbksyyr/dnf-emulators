package main

import (
	"context"
	"dnflocal/internal/characters"
	"encoding/binary"
	"fmt"
	"path/filepath"
	"testing"
)

// Same-template avatars are separate owned instances. Test the production
// login sender after reopening a temporary save, not just the row encoder.
func TestAvatarLoginDeliveryRetainsSameTemplateInstances(t *testing.T) {
	oldDelivery, oldCapacity := avatarEntryDelivery, avatarCapacityDelivery
	oldChannel, oldMode, oldLimit, oldBatch := avatarChannel, avatarRowMode, avatarRowLimit, avatarBatch
	t.Cleanup(func() {
		avatarEntryDelivery, avatarCapacityDelivery = oldDelivery, oldCapacity
		avatarChannel, avatarRowMode, avatarRowLimit, avatarBatch = oldChannel, oldMode, oldLimit, oldBatch
	})
	avatarEntryDelivery, avatarCapacityDelivery = true, false
	avatarChannel, avatarRowMode, avatarRowLimit, avatarBatch = "id14", "full", 0, false
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), "duplicates.sqlite")
	s, err := characters.Open(path)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { s.Close() })
	role, err := s.Create(ctx, "same-avatars", 11, make([]byte, 10))
	if err != nil {
		t.Fatal(err)
	}
	if err = s.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	slots := []uint16{0, 3, 4, 18}
	const template uint32 = 412600242 // Current captured PVF weapon-avatar fixture.
	for i, slot := range slots {
		item, err := s.Collect(ctx, role.ID, fmt.Sprintf("duplicate-test:%d", i), template, uint16(i))
		if err != nil {
			t.Fatal(err)
		}
		if _, err = s.MoveItem(ctx, role.ID, 0, item.Slot, 1, slot, template); err != nil {
			t.Fatal(err)
		}
	}
	if err = s.Close(); err != nil {
		t.Fatal(err)
	}
	s, err = characters.Open(path)
	if err != nil {
		t.Fatal(err)
	}
	var packets [][]byte
	err = deliverAvatarInventory(s, role.ID, func(kind byte, id uint16, body []byte) error {
		if kind != 0 || id != 13 {
			t.Fatalf("unexpected packet %d/%d", kind, id)
		}
		packets = append(packets, append([]byte(nil), body...))
		return nil
	})
	if err != nil {
		t.Fatal(err)
	}
	if len(packets) != 1 {
		t.Fatalf("restore should be one snapshot, got %d", len(packets))
	}
	body := packets[0]
	if len(body) != 5+224*len(slots) || binary.LittleEndian.Uint16(body[3:5]) != uint16(len(slots)) {
		t.Fatal("snapshot missing duplicate rows")
	}
	for i := range slots {
		if body[0] != 1 || binary.LittleEndian.Uint16(body[1:3]) != 0 {
			t.Fatalf("row %d envelope len=%d", i, len(body))
		}
		off := 5 + 224*i
		if binary.LittleEndian.Uint16(body[off:]) != slots[i] || binary.LittleEndian.Uint32(body[off+2:]) != template || binary.LittleEndian.Uint16(body[off+11:]) != uint16(i) {
			t.Fatalf("row %d lost its persisted slot/template/durability: %x", i, body[:16])
		}
	}
}
