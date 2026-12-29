package catalog

import (
	"testing"
)

func TestPotionGuidesThroughSourceObjects(t *testing.T) {
	g, e := LoadGameplay("../../../data/catalog/gameplay.json", "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07")
	if e != nil {
		t.Fatal(e)
	}
	if e = g.ImportObjectTutorialRewards("../../../data/catalog/tutorial-object-scripts.json"); e != nil {
		t.Fatal(e)
	}
	for _, room := range []uint32{53133, 57799, 57802, 76029} {
		n := 0
		for _, stage := range g.RoomRewards[room] {
			if stage == 38 {
				n++
			}
		}
		if n != 1 {
			t.Fatal("missing/duplicate source potion trigger", room, n)
		}
	}
}
