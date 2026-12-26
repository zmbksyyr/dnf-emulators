package world

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/hex"
	"path/filepath"
	"testing"
)

func TestRemoteAreaReloginAndSavedBadAnchorCanExitSeria(t *testing.T) {
	c, e := catalog.LoadWorld("../../../data/catalog/world.json")
	if e != nil {
		t.Fatal(e)
	}
	store, e := characters.Open(filepath.Join(t.TempDir(), "role.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer store.Close()
	if e = store.OpenWorld(context.Background()); e != nil {
		t.Fatal(e)
	}
	r, e := store.Create(context.Background(), "ExitTest", 16, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	old := characters.Position{Town: 38, Area: 2, X: 575, Y: 276}
	for _, start := range []characters.Position{old, {Town: 38, Area: 1, X: 561, Y: 234, Return: &old}} {
		s := Session{Catalog: &c, Store: store, Role: r, Position: start}
		p, e := s.ReloginPosition()
		if e != nil {
			t.Fatal(e)
		}
		if p.Return == nil || p.Return.Town != 38 || p.Return.Area != 0 {
			t.Fatal("remote area retained as direct room return", p)
		}
		if e = s.Validate(*p.Return); e != nil {
			t.Fatal("return point is not walkable", e)
		}
		s.Position = p
		request, _ := hex.DecodeString("2600000000000000ea02ae000526000000010000000000000500000000000000")
		packets, e := s.Handle(36, request)
		if e != nil {
			t.Fatal("captured Seria exit still rejected", e)
		}
		if s.Position.Area != 0 || len(packets) != 3 {
			t.Fatal("room exit incomplete", s.Position, packets)
		}
	}
}

func TestCurrentPVFReciprocalPortalSpawnMayPrecedeWalkableArea(t *testing.T) {
	c, e := catalog.LoadWorld("../../../data/catalog/world.json")
	if e != nil {
		t.Fatal(e)
	}
	store, e := characters.Open(filepath.Join(t.TempDir(), "area-three.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer store.Close()
	if e = store.OpenWorld(context.Background()); e != nil {
		t.Fatal(e)
	}
	r, e := store.Create(context.Background(), "AreaThree", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	r.Level = 14
	s := Session{Catalog: &c, Store: store, Role: r, Position: characters.Position{Town: 38, Area: 0, X: 1384, Y: 364}}
	request, _ := hex.DecodeString("26000000030000000b019a000526000000000000000000000000000000000000")
	packets, e := s.Handle(36, request)
	if e != nil {
		t.Fatal(e)
	}
	if s.Position.Town != 38 || s.Position.Area != 3 || s.Position.X != 267 || s.Position.Y != 154 || len(packets) != 3 {
		t.Fatal("PVF reciprocal portal transition failed", s.Position, packets)
	}
}
