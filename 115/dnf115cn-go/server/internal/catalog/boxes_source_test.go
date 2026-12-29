package catalog

import (
	"testing"
)

func TestActualDanjinBoxesRequireMaterialsAndYieldTwo(t *testing.T) {
	c, e := LoadBoxRules("../../../data/catalog/boxes-v115.json", "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07")
	if e != nil {
		t.Fatal(e)
	}
	for _, v := range []struct{ id, material, reward uint32 }{{490711328, 490708134, 490711262}, {490711329, 490708135, 490711263}} {
		b, ok := c.Boxes[v.id]
		if !ok || b.NeedMaterial != v.material || b.NeedMaterialCount != 1 || len(b.Booster) != 1 || b.Booster[0].Template != v.reward || b.Booster[0].Count != 2 {
			t.Fatalf("source mismatch %+v", b)
		}
		if _, ok = c.Items[v.reward]; !ok {
			t.Fatal("unresolved reward", v.reward)
		}
	}
}
