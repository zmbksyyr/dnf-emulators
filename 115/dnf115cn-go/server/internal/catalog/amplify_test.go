package catalog

import (
	"os"
	"testing"

	"dnflocal/internal/pvf"
)

func TestAmplifyCatalogFromRealPVF(t *testing.T) {
	path := os.Getenv("DNF_AMPLIFY_PVF")
	if path == "" {
		t.Skip("DNF_AMPLIFY_PVF not set")
	}
	archive, err := pvf.LoadArchive(pvf.Options{Path: path, MaxBytes: 2 << 30})
	if err != nil {
		t.Fatalf("load PVF: %v", err)
	}
	amp, err := ImportAmplification(archive)
	if err != nil {
		t.Fatalf("ImportAmplification: %v", err)
	}
	if amp.MinimumEquipmentLevel != 55 {
		t.Fatalf("minimum equipment level = %d, want 55", amp.MinimumEquipmentLevel)
	}
	if len(amp.Books) == 0 || len(amp.OptionNames) == 0 || len(amp.RarityNames) <= 2 {
		t.Fatalf("empty amplification tables")
	}
	option, err := amp.Option(3)
	if err != nil {
		t.Fatalf("option 3: %v", err)
	}
	if option != "[physical attack]" {
		t.Fatalf("option 3 = %q, want [physical attack]", option)
	}
	if amp.BaseValues[option] != 5 {
		t.Fatalf("base value for %s = %v, want 5", option, amp.BaseValues[option])
	}
	if len(amp.RarityNames) <= 2 || amp.RarityNames[2] != "rare" || amp.RarityWeights["rare"] != 1.0 {
		t.Fatalf("rarity[2] = %v / weight %v, want rare 1.0", amp.RarityNames, amp.RarityWeights)
	}
	book, ok, err := amp.Find(1286)
	if err != nil || !ok {
		t.Fatalf("book 1286: ok=%v err=%v", ok, err)
	}
	if book.Kind != AmplifyKindInvest || book.Option != "[all]" || book.Count != 1 {
		t.Fatalf("book 1286 = %+v", book)
	}
	randomBook, ok, err := amp.Find(8238)
	if err != nil || !ok || randomBook.Kind != AmplifyKindRandom {
		t.Fatalf("book 8238 = %+v ok=%v err=%v", randomBook, ok, err)
	}
	randomScript, err := amp.BookScript(8238)
	if err != nil {
		t.Fatalf("book 8238 script: %v", err)
	}
	levels, err := RandomLevels(randomScript)
	if err != nil {
		t.Fatalf("RandomLevels: %v", err)
	}
	wantLevels := []AmplifyLevel{{3, 50}, {4, 30}, {5, 15}, {6, 5}}
	if len(levels) != len(wantLevels) {
		t.Fatalf("levels = %+v, want %+v", levels, wantLevels)
	}
	for i := range levels {
		if levels[i] != wantLevels[i] {
			t.Fatalf("level[%d] = %+v, want %+v", i, levels[i], wantLevels[i])
		}
	}
	rarity, _, err := amp.RequireAmplifiable(100050240, 3)
	if err != nil {
		t.Fatalf("RequireAmplifiable(100050240,3): %v", err)
	}
	if rarity != "rare" {
		t.Fatalf("target rarity = %q, want rare", rarity)
	}
	value, err := amp.InitialValue(3, rarity)
	if err != nil || value != 5 {
		t.Fatalf("InitialValue = %d, err=%v; want 5", value, err)
	}
}
