package quest

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"path/filepath"
	"testing"
)

func TestCurrentPVFAdventureCollectionGuideOpensFromItsOwnPrerequisites(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	starter, e := catalog.LoadStarter("../../../data/catalog/starter.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	quests, e := catalog.LoadQuests("../../../data/catalog/quests.json")
	if e != nil {
		t.Fatal(e)
	}
	if quests.Source.Checksum != hash {
		t.Fatal("quest PVF mismatch")
	}
	gameplay, e := catalog.LoadGameplay("../../../data/catalog/gameplay.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	store, e := characters.Open(filepath.Join(t.TempDir(), "guide.sqlite"))
	if e != nil {
		t.Fatal(e)
	}
	defer store.Close()
	role, e := store.Create(context.Background(), "guide-role", 0, make([]byte, 10))
	if e != nil {
		t.Fatal(e)
	}
	s := Session{Catalog: &quests, Gameplay: &gameplay, Starter: &starter, Store: store, Role: role}
	found := false
	creatureFound := false
	for _, id := range s.Available(nil) {
		found = found || id == 21650
		creatureFound = creatureFound || id == 2109
	}
	if !found {
		t.Fatal("current PVF adventure collection guide 21650 is hidden")
	}
	if creatureFound {
		t.Fatal("current PVF creature-evolution quest ignored its creature requirement")
	}
}
