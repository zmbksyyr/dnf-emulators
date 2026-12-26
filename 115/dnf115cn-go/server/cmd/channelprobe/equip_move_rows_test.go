package main

import (
	"context"
	"database/sql"
	"encoding/binary"
	"os"
	"path/filepath"
	"testing"

	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
)

func TestEquipmentMoveRecordsPreserveGrowthStateAcrossSpaces(t *testing.T) {
	ctx := context.Background()
	tempBase := os.Getenv("GOTMPDIR")
	if tempBase == "" {
		tempBase = os.TempDir()
	}
	tempDir, err := os.MkdirTemp(tempBase, "module01-stage4-")
	if err != nil {
		t.Fatalf("create temp dir: %v", err)
	}
	defer os.RemoveAll(tempDir)
	dbPath := filepath.Join(tempDir, "module01-stage4-move.sqlite")
	store, err := characters.Open(dbPath, characters.Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatalf("open store: %v", err)
	}
	if err := store.OpenGameplay(ctx); err != nil {
		store.Close()
		t.Fatalf("OpenGameplay: %v", err)
	}
	if err := store.Close(); err != nil {
		t.Fatalf("close schema store: %v", err)
	}
	state := make([]byte, 212)
	binary.LittleEndian.PutUint16(state[0:2], 14)
	binary.LittleEndian.PutUint32(state[2:6], 100050240)
	state[10] = 3
	binary.LittleEndian.PutUint32(state[14:18], 0)
	state[18] = 0
	state[19] = 3
	binary.LittleEndian.PutUint16(state[20:22], 5)
	db, err := sql.Open("sqlite", dbPath)
	if err != nil {
		t.Fatalf("open seed db: %v", err)
	}
	db.SetMaxOpenConns(1)
	if _, err := db.Exec(`INSERT INTO items(id,character_id,space,slot,template,durability,origin) VALUES(35,2,0,12,100050240,60,'test:module01:stage4')`); err != nil {
		db.Close()
		t.Fatalf("insert item: %v", err)
	}
	if _, err := db.Exec(`INSERT INTO item_growth(item_id,character_id,state,updated_at) VALUES(35,2,?,'2026-12-24T15:34:47Z')`, state); err != nil {
		db.Close()
		t.Fatalf("insert growth: %v", err)
	}
	if err := db.Close(); err != nil {
		t.Fatalf("close seed db: %v", err)
	}
	store, err = characters.Open(dbPath, characters.Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatalf("reopen store: %v", err)
	}
	defer store.Close()

	assertGrowth := func(label string, row gamewire.ItemRecord, slot uint16, space byte) {
		t.Helper()
		if got := binary.LittleEndian.Uint16(row[0:2]); got != slot {
			t.Fatalf("%s slot=%d want %d", label, got, slot)
		}
		if got := row[10] & 0x1f; got != 3 {
			t.Fatalf("%s reinforcement=%d want 3", label, got)
		}
		if row[19] != 3 || binary.LittleEndian.Uint16(row[20:22]) != 5 {
			t.Fatalf("%s type=%d value=%d want 3/5", label, row[19], binary.LittleEndian.Uint16(row[20:22]))
		}
		body := gamewire.ItemList(space, []gamewire.ItemRecord{row}, false)
		if len(body) != 3+212 || body[0] != space || binary.LittleEndian.Uint16(body[1:3]) != 1 {
			t.Fatalf("%s NOTI14 header len=%d space=%d count=%d", label, len(body), body[0], binary.LittleEndian.Uint16(body[1:3]))
		}
		payload := body[3:]
		if payload[10]&0x1f != 3 || payload[19] != 3 || binary.LittleEndian.Uint16(payload[20:22]) != 5 {
			t.Fatalf("%s NOTI14 row rein=%d type=%d value=%d", label, payload[10]&0x1f, payload[19], binary.LittleEndian.Uint16(payload[20:22]))
		}
	}

	// Carry the +3/type3/value5 item from the bag (space0 slot12) onto the
	// character (space3 slot14), then move it back.
	result, err := store.SwapEquipmentSlots(ctx, 2, 0, 12, 3, 14, 100050240, 0)
	if err != nil {
		t.Fatalf("SwapEquipmentSlots to worn: %v", err)
	}
	latest, err := store.Items(ctx, 2)
	if err != nil {
		t.Fatalf("Items after equip: %v", err)
	}
	sourceRow, destinationRow, err := equipmentMoveRecords(result, latest, 12, 14)
	if err != nil {
		t.Fatalf("equipmentMoveRecords to worn: %v", err)
	}
	if sourceRow != gamewire.EmptyItemRecord(12) {
		t.Fatalf("equip source row is not empty slot 12: %x", sourceRow[:12])
	}
	assertGrowth("equip destination", destinationRow, 14, 3)

	result, err = store.SwapEquipmentSlots(ctx, 2, 3, 14, 0, 12, 100050240, 0)
	if err != nil {
		t.Fatalf("SwapEquipmentSlots back to bag: %v", err)
	}
	latest, err = store.Items(ctx, 2)
	if err != nil {
		t.Fatalf("Items after unequip: %v", err)
	}
	sourceRow, destinationRow, err = equipmentMoveRecords(result, latest, 14, 12)
	if err != nil {
		t.Fatalf("equipmentMoveRecords back to bag: %v", err)
	}
	if sourceRow != gamewire.EmptyItemRecord(14) {
		t.Fatalf("unequip source row is not empty slot 14: %x", sourceRow[:12])
	}
	assertGrowth("unequip destination", destinationRow, 12, 0)
}
