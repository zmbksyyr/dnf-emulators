package world

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/hex"
	"path/filepath"
	"testing"
)

func TestCapturedCurrentWorldMapTransportFromSeriaToWestCoast(t *testing.T) {
	catalogue, err := catalog.LoadWorld("../../../data/catalog/world.json")
	if err != nil {
		t.Fatal(err)
	}
	store, err := characters.Open(filepath.Join(t.TempDir(), "transport.db"))
	if err != nil {
		t.Fatal(err)
	}
	defer store.Close()
	if err = store.OpenWorld(context.Background()); err != nil {
		t.Fatal(err)
	}
	role, err := store.Create(context.Background(), "Transport", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	role.Level = 15
	origin := characters.Position{Town: 38, Area: 0, X: 803, Y: 254}
	session := Session{Catalog: &catalogue, Store: store, Role: role, Position: characters.Position{Town: 38, Area: 1, X: 561, Y: 234, Return: &origin}}
	request, _ := hex.DecodeString("28000000000000009101ba000526000000010000000000000500000000000000")
	packets, err := session.Handle(36, request)
	if err != nil {
		t.Fatal(err)
	}
	if session.Position.Town != 40 || session.Position.Area != 0 || session.Position.X != 401 || session.Position.Y != 186 || len(packets) != 3 {
		t.Fatal("current world-map transport did not commit", session.Position, packets)
	}
}

func TestOrdinaryNonAdjacentAreaChangeIsStillRejected(t *testing.T) {
	catalogue, err := catalog.LoadWorld("../../../data/catalog/world.json")
	if err != nil {
		t.Fatal(err)
	}
	store, err := characters.Open(filepath.Join(t.TempDir(), "transport-reject.db"))
	if err != nil {
		t.Fatal(err)
	}
	defer store.Close()
	if err = store.OpenWorld(context.Background()); err != nil {
		t.Fatal(err)
	}
	role, _ := store.Create(context.Background(), "NoTransport", 0, make([]byte, 12))
	role.Level = 15
	session := Session{Catalog: &catalogue, Store: store, Role: role, Position: characters.Position{Town: 38, Area: 1, X: 561, Y: 234}}
	request, _ := hex.DecodeString("28000000000000009101ba000026000000010000000000000000000000000000")
	if _, err = session.Handle(36, request); err == nil {
		t.Fatal("unmarked non-adjacent area change was accepted")
	}
}
