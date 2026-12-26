package world

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/binary"
	"testing"
)

func TestSelectorReturnUsesCurrentSourceOriginWithoutGrantOrRelocation(t *testing.T) {
	c, e := catalog.LoadWorld("../../../data/catalog/world.json")
	if e != nil {
		t.Fatal(e)
	}
	origin := characters.Position{Town: 38, Area: 2, X: 575, Y: 276}
	s := Session{Catalog: &c, Role: characters.Role{ID: 9, Level: 1}, Position: origin}
	for n := 0; n < 2; n++ {
		packets, e := s.ReturnFromSelector(nil)
		if e != nil {
			t.Fatal(e)
		}
		if len(packets) != 2 || packets[0].Kind != 0 || packets[0].ID != 23 || packets[1].ID != 24 {
			t.Fatal("incorrect selector return reply", packets)
		}
		b := packets[1].Body
		if len(b) != 19 || binary.LittleEndian.Uint32(b) != 38 || binary.LittleEndian.Uint32(b[4:]) != 2 || binary.LittleEndian.Uint16(b[10:]) != 9 || binary.LittleEndian.Uint16(b[12:]) != 575 || binary.LittleEndian.Uint16(b[14:]) != 276 {
			t.Fatal("selector return lost actor or saved source coordinates", b)
		}
		if s.Position != origin {
			t.Fatal("selector cancel changed saved town")
		}
	}
	if _, e = s.ReturnFromSelector([]byte{1}); e == nil {
		t.Fatal("unknown cancel payload accepted")
	}
	s.Position = characters.Position{Town: 38, Area: 1, X: 561, Y: 234}
	if _, e = s.ReturnFromSelector(nil); e == nil {
		t.Fatal("non-selector area accepted")
	}
}
