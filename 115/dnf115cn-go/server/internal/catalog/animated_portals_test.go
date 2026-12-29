package catalog

import "testing"

func TestWestCoastAnimatedSeriaGateFromPVF(t *testing.T) {
	w, err := LoadWorld("../../../data/catalog/world.json")
	if err != nil {
		t.Fatal(err)
	}
	a := w.Areas["40/0"]
	got, err := animatedTownPortals(a.Map.Cells)
	if err != nil {
		t.Fatal(err)
	}
	want := Portal{Bounds: [4]int32{473, 127, 100, 30}, Town: 38, Area: 1}
	if len(got) != 1 || got[0] != want {
		t.Fatalf("West Coast animated gate: %+v", got)
	}
	for _, p := range a.Portals {
		if p == want {
			return
		}
	}
	t.Fatal("source animated gate missing from runtime portal projection")
}
