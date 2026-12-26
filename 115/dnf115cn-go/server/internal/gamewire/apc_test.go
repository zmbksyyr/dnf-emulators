package gamewire

import (
	"dnflocal/internal/catalog"
	"encoding/binary"
	"testing"
)

func TestSourcePriestIntroIncludesItsAPC(t *testing.T) {
	d, e := catalog.LoadDungeons("../../../data/catalog/all-tutorial-staged/tutorial-dungeons.json", "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07")
	if e != nil {
		t.Fatal(e)
	}
	dg, e := d.Find(7125)
	if e != nil {
		t.Fatal(e)
	}
	for _, r := range dg.Rooms {
		if r.ID == 57801 {
			if len(r.AICharacters) != 1 || r.AICharacters[0].Template != 70001 || !r.AICharacters[0].Friendly {
				t.Fatal("source intro APC missing")
			}
			b, e := StartMap(r, 1)
			if e != nil {
				t.Fatal(e)
			}
			t.Logf("CN_APC_FRAME=%x", b)
			if len(b) != 85 || b[36] != 2 {
				t.Fatal("APC was omitted from shared actor list")
			}
			off := 37 + 22
			if binary.LittleEndian.Uint16(b[off+6:]) != 12288 || binary.LittleEndian.Uint32(b[off+8:]) != 70001 || b[off+13] != 5 {
				t.Fatal("APC identity/type not isolated from player/monster identities")
			}
			return
		}
	}
	t.Fatal("intro source map missing")
}
