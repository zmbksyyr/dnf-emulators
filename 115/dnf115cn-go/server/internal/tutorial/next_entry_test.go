package tutorial

import (
	"dnflocal/internal/catalog"
	"testing"
)

func TestNextEntryRestoresContextBeforeMap(t *testing.T) {
	s := Session{Gate: true, Normal: true, Dungeon: catalog.Dungeon{ID: 13, NoFatigue: true}, Room: catalog.Room{ID: 57912}, Actor: 10}
	p, e := s.StartAfterResult()
	if e != nil {
		t.Fatal(e)
	}
	if len(p) != 3 || p[0].ID != 27 || len(p[0].Body) != 45 || p[1].ID != 28 || p[2].ID != 29 {
		t.Fatal("next entry lacks context or wrong order")
	}
	if _, e = s.StartAfterResult(); e == nil {
		t.Fatal("duplicate entry accepted")
	}
}
