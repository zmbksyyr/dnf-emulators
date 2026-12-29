package catalog

import "testing"

func TestCurrentPVFLevelThreeSmartDropCoverageAndClearCard(t *testing.T) {
	const source = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	g, err := LoadGameplay("../../../data/catalog/gameplay.json", source)
	if err != nil {
		t.Fatal(err)
	}
	rows := g.SmartDropCandidates[3]
	counts := map[int32]int{}
	for _, row := range rows {
		counts[row.Rarity]++
		item, ok := g.Items[row.ID]
		if !ok || item.ID != row.ID || item.Stackable {
			t.Fatalf("level-three source item %d was not imported as equipment", row.ID)
		}
	}
	if len(rows) != 192 || counts[0] != 127 || counts[1] != 65 {
		t.Fatalf("level-three source coverage rows=%d rarity=%v", len(rows), counts)
	}
	dungeons, err := LoadDungeons("../../../data/catalog/quest-dungeons.json", source)
	if err != nil {
		t.Fatal(err)
	}
	d, err := dungeons.Find(3)
	if err != nil {
		t.Fatal(err)
	}
	// The current default clear-card row is 100%, and its level-three rarity
	// outcomes are fully covered by the level-three smart-drop source row.
	for i := 0; i < 128; i++ {
		id, err := g.FreeClearCard(d)
		if err != nil || id == 0 {
			t.Fatalf("level-three clear card missing on iteration %d: id=%d err=%v", i, id, err)
		}
		if _, ok := g.Items[id]; !ok {
			t.Fatalf("clear card selected unimported item %d", id)
		}
	}
}
