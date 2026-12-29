package world

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/hex"
	"path/filepath"
	"testing"
)

func TestCapturedWestCoastAnimatedEntryReturnsToWestCoast(t *testing.T) {
	c, err := catalog.LoadWorld("../../../data/catalog/world.json")
	if err != nil {
		t.Fatal(err)
	}
	ctx := context.Background()
	store, err := characters.Open(filepath.Join(t.TempDir(), "world.sqlite"))
	if err != nil {
		t.Fatal(err)
	}
	defer store.Close()
	if err = store.OpenWorld(ctx); err != nil {
		t.Fatal(err)
	}
	role, err := store.Create(ctx, "AnimatedGate", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	role.Level = 15
	origin := characters.Position{Town: 40, Area: 0, X: 523, Y: 150}
	s := Session{Catalog: &c, Store: store, Role: role, Position: origin}
	// Actual rejected request from v63, 2026-09-15T07:48:44Z.
	request, _ := hex.DecodeString("2600000001000000200237010528000000000000000000000000000000000000")
	if _, err = s.Handle(36, request); err != nil {
		t.Fatal("captured animated gate rejected", err)
	}
	if s.Position.Return == nil || *s.Position.Return != origin {
		t.Fatal("lost owning West Coast return", s.Position)
	}
	p, err := s.ReloginPosition()
	if err != nil {
		t.Fatal(err)
	}
	if p.Return == nil || *p.Return != origin {
		t.Fatal("relogin replaced owning city", p)
	}
	s.Position = p
	if _, err = s.PreviousVillage(nil); err != nil {
		t.Fatal(err)
	}
	if s.Position != origin {
		t.Fatal("exit returned to wrong city", s.Position)
	}
}
