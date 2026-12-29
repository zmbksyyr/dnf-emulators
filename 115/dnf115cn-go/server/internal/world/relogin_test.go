package world

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"testing"
)

func TestCompletedReloginUsesPVFSeriaGateAndPreservesReturn(t *testing.T) {
	c, err := catalog.LoadWorld("../../../data/catalog/world.json")
	if err != nil {
		t.Fatal(err)
	}
	origin := characters.Position{Town: 38, Area: 0, X: 1677, Y: 222}
	s := Session{Catalog: &c, Role: characters.Role{Level: 1}, Position: origin}
	p, err := s.ReloginPosition()
	if err != nil {
		t.Fatal(err)
	}
	if p.Town != 38 || p.Area != 1 || p.X != 561 || p.Y != 234 || p.Return == nil || *p.Return != origin {
		t.Fatalf("unexpected PVF Seria destination: %+v", p)
	}
	if s.Position != origin {
		t.Fatal("login resolution mutated tutorial landing")
	}
	s.Position = p
	again, err := s.ReloginPosition()
	if err != nil || again != p {
		t.Fatal("room relogin lost its return route", err)
	}
}

func TestCurrentWestCoastSavedPositionRelogsWithoutInventingSeriaRoom(t *testing.T) {
	c, err := catalog.LoadWorld("../../../data/catalog/world.json")
	if err != nil {
		t.Fatal(err)
	}
	saved := characters.Position{Town: 40, Area: 7, X: 1061, Y: 231}
	s := Session{Catalog: &c, Role: characters.Role{ID: 9, Level: 14}, Position: saved}
	got, err := s.ReloginPosition()
	if err != nil {
		t.Fatal(err)
	}
	if got.Town != 38 || got.Area != 1 || got.Return == nil || got.Return.Town != 38 || got.Return.Area != 0 {
		t.Fatalf("invalid West Coast save did not recover through a source Seria room: %+v", got)
	}
	if err = s.Validate(got); err != nil {
		t.Fatalf("recovered position is invalid: %v", err)
	}
}

func TestLevelFifteenWestCoastSavedPositionIsPreserved(t *testing.T) {
	c, err := catalog.LoadWorld("../../../data/catalog/world.json")
	if err != nil {
		t.Fatal(err)
	}
	saved := characters.Position{Town: 40, Area: 7, X: 1061, Y: 231}
	s := Session{Catalog: &c, Role: characters.Role{ID: 9, Level: 15}, Position: saved}
	got, err := s.ReloginPosition()
	if err != nil || got.Town != 38 || got.Area != 1 || got.Return == nil || got.Return.Town != 40 || got.Return.Area != 0 {
		t.Fatalf("valid West Coast save did not enter a source Seria room: %+v %v", got, err)
	}
}
