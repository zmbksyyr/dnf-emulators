package quest

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/world"
	"encoding/hex"
	"path/filepath"
	"testing"
)

func TestCapturedCurrentReachRangeCommandProgressesPVFQuest(t *testing.T) {
	const source = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	starter, err := catalog.LoadStarter("../../../data/catalog/starter.json", source)
	if err != nil {
		t.Fatal(err)
	}
	quests, err := catalog.LoadQuests("../../../data/catalog/quests.json")
	if err != nil {
		t.Fatal(err)
	}
	gameplay, err := catalog.LoadGameplay("../../../data/catalog/gameplay.json", source)
	if err != nil {
		t.Fatal(err)
	}
	worldCatalog, err := catalog.LoadWorld("../../../data/catalog/world.json")
	if err != nil {
		t.Fatal(err)
	}
	store, err := characters.Open(filepath.Join(t.TempDir(), "range.db"))
	if err != nil {
		t.Fatal(err)
	}
	defer store.Close()
	ctx := context.Background()
	if err = store.OpenQuests(ctx); err != nil {
		t.Fatal(err)
	}
	if err = store.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	role, err := store.Create(ctx, "ReachRange", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	role.Level = 15
	if err = store.AcceptQuest(ctx, role.ID, 3160, source, 1); err != nil {
		t.Fatal(err)
	}
	worldSession := &world.Session{Catalog: &worldCatalog, Store: store, Role: role, Position: characters.Position{Town: 40, Area: 3, X: 1034, Y: 180}}
	session := Session{Catalog: &quests, Gameplay: &gameplay, Starter: &starter, Store: store, Role: role, World: worldSession}
	request, _ := hex.DecodeString("2100580c000000000000000000000000")
	packets, err := session.Handle(33, request)
	if err != nil {
		t.Fatal(err)
	}
	if len(packets) != 4 || packets[0].Kind != 1 || packets[0].ID != 33 || len(packets[0].Body) != 7 {
		t.Fatalf("range quest refresh packets=%d", len(packets))
	}
	states, err := store.Quests(ctx, role.ID, source)
	if err != nil {
		t.Fatal(err)
	}
	for _, state := range states {
		if state.ID == 3160 {
			if state.Remaining != 0 {
				t.Fatalf("range quest remaining=%d", state.Remaining)
			}
			return
		}
	}
	t.Fatal("range quest state missing")
}
