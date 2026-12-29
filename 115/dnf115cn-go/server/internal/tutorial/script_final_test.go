package tutorial

import (
	"dnflocal/internal/catalog"
	"encoding/binary"
	"testing"
)

func TestImperialFinalUsesBothSourceCinematicDestroys(t *testing.T) {
	d, e := catalog.LoadDungeons("../../../data/catalog/all-tutorial-staged/tutorial-dungeons.json", "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07")
	if e != nil {
		t.Fatal(e)
	}
	dg, e := d.Find(100005277)
	if e != nil {
		t.Fatal(e)
	}
	for _, r := range dg.Rooms {
		if r.ID == 100017906 {
			if len(r.ScriptClearRows) != 2 || r.ScriptClearRows[0] != 0 || r.ScriptClearRows[1] != 1 {
				t.Fatal("missing final-scene actor condition")
			}
			s := Session{Actor: 3, Room: r, Dungeon: dg, Active: true, Loaded: true}
			for i := uint32(0); i < 2; i++ {
				b := make([]byte, 88)
				binary.LittleEndian.PutUint32(b, 4096+i)
				binary.LittleEndian.PutUint16(b[4:], 65535)
				packets, e := s.Handle(39, b)
				if e != nil {
					t.Fatal(e)
				}
				if i == 0 && s.Completed {
					t.Fatal("cleared before final second actor was removed")
				}
				if i == 1 && (!s.Completed || packets[len(packets)-1].ID != 31) {
					t.Fatal("scripted ending stayed stuck")
				}
				for _, p := range packets {
					if p.ID == 115 {
						t.Fatal("fabricated combat-boss acknowledgement")
					}
				}
			}
			return
		}
	}
	t.Fatal("final map missing")
}
