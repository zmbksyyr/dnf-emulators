package tutorial

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/binary"
	"encoding/hex"
	"path/filepath"
	"testing"
)

func TestCapturedEmptyFirstPotionDragClearsRealSource(t *testing.T) {
	ctx := context.Background()
	store, e := characters.Open(filepath.Join(t.TempDir(), "drag.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer store.Close()
	if e = store.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	if e = store.OpenQuests(ctx); e != nil {
		t.Fatal(e)
	}
	r, e := store.Create(ctx, "DragTest", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	g := catalog.Gameplay{Items: map[uint32]catalog.Item{8474: {ID: 8474, Kind: "[waste]", Stackable: true, StackLimit: 1000}}}
	if _, e = store.TutorialReward(ctx, r.ID, "test", 38, 8474, 1, 1000); e != nil {
		t.Fatal(e)
	}
	s := Session{Store: store, Role: r.ID, Gameplay: &g}
	b, _ := hex.DecodeString("00040000000000000000000003001a21000000000000ffffffff000000000000")
	packets, e := s.Handle(19, b)
	if e != nil {
		t.Fatal(e)
	}
	if len(packets) != 1 || packets[0].ID != 19 {
		t.Fatal("move must use the native incremental ACK without a duplicate full op13 rebuild", packets)
	}
	if binary.LittleEndian.Uint32(packets[0].Body[4:]) != 1 {
		t.Fatal("incremental ACK did not carry the committed quantity")
	}
	if _, e = s.Handle(19, b); e == nil {
		t.Fatal("stale repeated movement accepted")
	}
}

func TestEmptyFirstFullStackMoveAcknowledgesActualQuantity(t *testing.T) {
	ctx := context.Background()
	store, e := characters.Open(filepath.Join(t.TempDir(), "drag-three.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer store.Close()
	if e = store.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	if e = store.OpenQuests(ctx); e != nil {
		t.Fatal(e)
	}
	r, e := store.Create(ctx, "DragThree", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	if _, e = store.TutorialReward(ctx, r.ID, "test-three", 38, 8474, 3, 1000); e != nil {
		t.Fatal(e)
	}
	g := catalog.Gameplay{Items: map[uint32]catalog.Item{8474: {ID: 8474, Kind: "[waste]", Stackable: true, StackLimit: 1000}}}
	s := Session{Store: store, Role: r.ID, Gameplay: &g}
	b, _ := hex.DecodeString("00040000000000000000000003001a21000000000000ffffffff000000000000")
	packets, e := s.Handle(19, b)
	if e != nil {
		t.Fatal(e)
	}
	if got := binary.LittleEndian.Uint32(packets[0].Body[4:]); got != 3 {
		t.Fatalf("ACK moved count=%d, want 3", got)
	}
}
