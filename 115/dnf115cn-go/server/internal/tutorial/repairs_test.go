package tutorial

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/binary"
	"encoding/hex"
	"fmt"
	"path/filepath"
	"testing"
)

func TestCapturedTutorialBossCheck48Bytes(t *testing.T) {
	p, e := hex.DecodeString("0100081000000000000000000001000000fe4b000000000000c803defe00000000000000000000000000000000000000")
	if e != nil {
		t.Fatal(e)
	}
	monsters := make([]catalog.Monster, 9)
	for i := range monsters {
		monsters[i] = catalog.Monster{Row: uint32(i), Template: 109015946, Level: 1}
	}
	monsters[8] = catalog.Monster{Row: 8, Template: 75099, Level: 1, Rank: 3}
	s := Session{Actor: 1, Active: true, Loaded: true, Room: catalog.Room{ID: 100008883, X: 4, Monsters: monsters}, Dungeon: catalog.Dungeon{Boss: [2]byte{4, 0}}, Dead: map[uint16]bool{4104: true}}
	packets, e := s.Handle(117, p)
	if e != nil || len(packets) != 2 || packets[0].ID != 115 || packets[1].ID != 31 || !s.Completed {
		t.Fatalf("tutorial boss %v %v", packets, e)
	}
	if hex.EncodeToString(packets[0].Body) != "01010810" {
		t.Fatal("boss acknowledgement identity")
	}
	p[0] = 2
	if _, e = s.Handle(117, p); e == nil {
		t.Fatal("foreign actor accepted")
	}
}

func TestConfirmedBossDeathDoesNotWaitForMinions(t *testing.T) {
	s := Session{Actor: 1, Active: true, Loaded: true, Room: catalog.Room{ID: 1, X: 3, Monsters: []catalog.Monster{{Row: 0, Template: 5, Team: 100}, {Row: 1, Template: 6, Team: 100}}}, Dungeon: catalog.Dungeon{Boss: [2]byte{3, 0}}, Dead: map[uint16]bool{4096: true}}
	p := make([]byte, 48)
	binary.LittleEndian.PutUint16(p, 1)
	binary.LittleEndian.PutUint16(p[2:], 4096)
	packets, e := s.Handle(117, p)
	if e != nil || len(packets) != 2 || !s.Completed || s.Dead[4097] {
		t.Fatal("boss death did not open result independently of minions", e)
	}
}

func TestMedicineGrantConsumeAndUnequip(t *testing.T) {
	for job := byte(0); job < 18; job++ {
		t.Run(fmt.Sprintf("profession_%d", job), func(t *testing.T) { testMedicineGrantConsumeAndUnequip(t, job) })
	}
}
func testMedicineGrantConsumeAndUnequip(t *testing.T, job byte) {
	ctx := context.Background()
	store, e := characters.Open(filepath.Join(t.TempDir(), "repair.sqlite"), characters.Policy{InitialFatigue: 156})
	if e != nil {
		t.Fatal(e)
	}
	defer store.Close()
	if e = store.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	r, e := store.Create(ctx, "RepairTest", job, make([]byte, 10))
	if e != nil {
		t.Fatal(e)
	}
	g := catalog.Gameplay{Source: catalog.Starter{}.Source, Items: map[uint32]catalog.Item{8474: {ID: 8474, Kind: "[waste]", Stackable: true, StackLimit: 1000}, 400320513: {ID: 400320513, Kind: "[ring]"}}, TutorialRewards: map[uint32]catalog.TutorialReward{38: {Stage: 38, Item: 8474, Amount: 1}}, RoomRewards: map[uint32][]uint32{100008881: {38}}}
	s := Session{Actor: uint16(r.ID), Role: r.ID, Store: store, Gameplay: &g, Active: true, Loaded: true, Room: catalog.Room{ID: 100008881}}
	flag, _ := hex.DecodeString("00260000000100000000000000000000")
	if _, e = s.Handle(143, flag); e != nil {
		t.Fatal(e)
	}
	if _, e = s.Handle(143, flag); e != nil {
		t.Fatal(e)
	}
	items, _ := store.Items(ctx, r.ID)
	if len(items) != 1 || items[0].Slot != 3 || items[0].Quantity != 1 {
		t.Fatalf("medicine missing/duplicated %v", items)
	}
	use := make([]byte, 16)
	binary.LittleEndian.PutUint16(use, 3)
	binary.LittleEndian.PutUint32(use[7:], 8474)
	packets, e := s.Handle(44, use)
	if e != nil || len(packets) != 2 || len(packets[0].Body) != 12 {
		t.Fatalf("consume %v %v", packets, e)
	}
	if got := binary.LittleEndian.Uint32(packets[1].Body[5:9]); got != 0xffffffff {
		t.Fatalf("used potion became an item instead of an empty slot: %x", got)
	}
	if _, e = s.Handle(44, use); e == nil {
		t.Fatal("consumed potion reused")
	}
	if replay, err := s.Handle(143, flag); err != nil || len(replay) != 0 {
		t.Fatal("depleted reward replay must not send a placeholder item", err)
	}
	items, _ = store.Items(ctx, r.ID)
	if len(items) != 0 {
		t.Fatal("used tutorial reward regranted")
	}
	ring, e := store.Collect(ctx, r.ID, "ring", 400320513, 0)
	if e != nil {
		t.Fatal(e)
	}
	if _, e = store.MoveItem(ctx, r.ID, 0, ring.Slot, 3, 21, ring.Template); e != nil {
		t.Fatal(e)
	}
	move := make([]byte, 32)
	move[0] = 3
	binary.LittleEndian.PutUint16(move[1:], 21)
	binary.LittleEndian.PutUint32(move[3:], ring.Template)
	binary.LittleEndian.PutUint32(move[7:], 1)
	binary.LittleEndian.PutUint16(move[12:], 9)
	binary.LittleEndian.PutUint32(move[22:], 0xffffffff)
	packets, e = s.Handle(19, move)
	if e != nil || len(packets) != 3 || packets[1].Body[0] != 3 || packets[2].Body[0] != 0 {
		t.Fatalf("unequip %v %v", packets, e)
	}
	items, _ = store.Items(ctx, r.ID)
	if len(items) != 1 || items[0].Space != 0 || items[0].Slot != 9 {
		t.Fatal("unequip not stored")
	}
	if _, e = store.MoveItem(ctx, r.ID, 0, 9, 3, 21, ring.Template); e != nil {
		t.Fatal(e)
	}
	// User's v31 right-click removal: empty bag slot 10 comes first.
	captured, _ := hex.DecodeString("000a0000000000010000000315000168dc1700000000ffffffff000000000000")
	packets, e = s.Handle(19, captured)
	if e != nil {
		t.Fatal("captured reverse removal rejected", e)
	}
	if binary.LittleEndian.Uint32(packets[1].Body[5:9]) != 0xffffffff {
		t.Fatal("worn source not cleared")
	}
	items, _ = store.Items(ctx, r.ID)
	if len(items) != 1 || items[0].Space != 0 || items[0].Slot != 10 {
		t.Fatal("reverse removal did not persist")
	}
	if _, e = s.Handle(19, captured); e == nil {
		t.Fatal("stale removal accepted twice")
	}
}
