package catalog

import "testing"

func TestCurrentPVFMagicSealSwordHasCompletePlan(t *testing.T) {
	gameplay, err := LoadGameplay("../../../data/catalog/gameplay.json", "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07")
	if err != nil {
		t.Fatal(err)
	}
	randomOptions, err := LoadRandomOptions("../../../data/catalog/random-options.json", gameplay.Source.Checksum)
	if err != nil {
		t.Fatal(err)
	}
	item, ok := gameplay.Items[101040191]
	if !ok {
		t.Fatal("captured magic-seal sword missing")
	}
	plan, err := randomOptions.Resolve(item)
	if err != nil {
		t.Fatal(err)
	}
	if plan.Cost != 100 || len(plan.Groups) != 3 || len(plan.Quantity) == 0 {
		t.Fatalf("plan=%+v", plan)
	}
	rolled, err := plan.Roll()
	if err != nil || len(rolled) < 1 || len(rolled) > 2 {
		t.Fatal(rolled, err)
	}
	for _, option := range rolled {
		if option.Type == 0 {
			t.Fatal("empty rolled option")
		}
	}
}

func TestCurrentPVFMagicSealArmorUsesMaterialSlotGroups(t *testing.T) {
	gameplay, err := LoadGameplay("../../../data/catalog/gameplay.json", "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07")
	if err != nil {
		t.Fatal(err)
	}
	randomOptions, err := LoadRandomOptions("../../../data/catalog/random-options.json", gameplay.Source.Checksum)
	if err != nil {
		t.Fatal(err)
	}
	for _, id := range []uint32{100070196, 100120190, 100170180, 100220173, 100270172} {
		item, ok := gameplay.Items[id]
		if !ok {
			t.Fatalf("current PVF armor %d missing", id)
		}
		plan, err := randomOptions.Resolve(item)
		if err != nil {
			t.Fatalf("armor %d: %v", id, err)
		}
		if plan.Cost != 100 || len(plan.Groups) != 3 || len(plan.Quantity) == 0 {
			t.Fatalf("armor %d plan=%+v", id, plan)
		}
	}
}
