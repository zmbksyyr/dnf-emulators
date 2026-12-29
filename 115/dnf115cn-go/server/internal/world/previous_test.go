package world

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/binary"
	"path/filepath"
	"testing"
)

func TestCurrentCNPreviousVillageDirectlyLeavesSingleSeriaArea(t *testing.T) {
	c, e := catalog.LoadWorld("../../../data/catalog/world.json")
	if e != nil {
		t.Fatal(e)
	}
	store, e := characters.Open(filepath.Join(t.TempDir(), "previous.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer store.Close()
	if e = store.OpenWorld(context.Background()); e != nil {
		t.Fatal(e)
	}
	r, e := store.Create(context.Background(), "PreviousTest", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	origin := characters.Position{Town: 38, Area: 0, X: 622, Y: 196}
	s := Session{Catalog: &c, Store: store, Role: r, Position: characters.Position{Town: 38, Area: 1, X: 561, Y: 234, Return: &origin}}
	packets, e := s.PreviousVillage(nil)
	if e != nil {
		t.Fatal(e)
	}
	if s.Position != origin || len(packets) != 2 || packets[0].ID != 23 || packets[1].ID != 24 {
		t.Fatal("previous-village did not directly restore the source area", s.Position, packets)
	}
	stored, e := store.LoadPosition(context.Background(), r.ID, c.Source.Checksum, characters.Position{})
	if e != nil || stored != origin {
		t.Fatal("previous-village origin was not persisted", stored, e)
	}
}

func TestWalkingAcrossSeriaRoomBottomDoesNotLeaveWithoutDoorCommand(t *testing.T) {
	catalogue, err := catalog.LoadWorld("../../../data/catalog/world.json")
	if err != nil {
		t.Fatal(err)
	}
	store, err := characters.Open(filepath.Join(t.TempDir(), "walk-exit.db"))
	if err != nil {
		t.Fatal(err)
	}
	defer store.Close()
	if err = store.OpenWorld(context.Background()); err != nil {
		t.Fatal(err)
	}
	role, err := store.Create(context.Background(), "WalkExit", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	origin := characters.Position{Town: 38, Area: 0, X: 722, Y: 174}
	session := Session{Catalog: &catalogue, Store: store, Role: role, Position: characters.Position{Town: 38, Area: 1, X: 561, Y: 234, Return: &origin}}
	request := make([]byte, 7)
	binary.LittleEndian.PutUint16(request, 500)
	binary.LittleEndian.PutUint16(request[2:], 340)
	packets, err := session.Handle(35, request)
	if err != nil {
		t.Fatal(err)
	}
	if session.Position.Town != 38 || session.Position.Area != 1 || session.Position.X != 500 || session.Position.Y != 340 || session.Position.Return == nil || *session.Position.Return != origin || len(packets) != 0 {
		t.Fatal(session.Position, packets)
	}
}
