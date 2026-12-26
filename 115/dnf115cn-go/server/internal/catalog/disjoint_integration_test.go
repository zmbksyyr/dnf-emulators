package catalog

import "testing"

func TestCurrentPVFDisjointProjectionForCapturedRing(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	g, e := LoadGameplay("../../../data/catalog/gameplay-disjoint-staged.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	reward, e := g.DisjointEquipment(400320513)
	if e != nil {
		t.Fatal(e)
	}
	if reward.Template != 3037 || reward.Count != 3 || g.Items[reward.Template].Source.Path != "stackable/material/cubepiece_clear.stk" {
		t.Fatalf("current PVF reward=%+v definition=%+v", reward, g.Items[reward.Template])
	}
}
