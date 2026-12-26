package catalog

import (
	"dnflocal/internal/pvf"
	"testing"
)

func TestCurrentPVFNormalLevelFiveClearGoldRange(t *testing.T) {
	cfg := defaultTestOrdinaryConfig()
	// Real PVF level5 gold row: min=13, max=44; ClearGoldMultipliers[0]
	// from the -1 block is 1.0199999809, so the result is in [13,44].
	g := buildTestOrdinaryGameplay(t, cfg)
	d := Dungeon{ID: 5, Basis: 5}
	if g.ClearDisabled(d) {
		t.Fatal("ordinary dungeon unexpectedly has [disable clear reward]")
	}
	for i := 0; i < 256; i++ {
		gold, err := g.ClearCardGold(d)
		if err != nil {
			t.Fatal(err)
		}
		if gold < 13 || gold > 44 {
			t.Fatalf("clear gold amount=%d outside [13,44]", gold)
		}
	}
	disabled := Dungeon{ID: 5, Basis: 5, Source: Script{Cells: []pvf.Token{testOrdinaryTag("[disable clear reward]")}}}
	gold, err := g.ClearCardGold(disabled)
	if err != nil || gold != 0 {
		t.Fatalf("disabled clear gold=%d err=%v", gold, err)
	}
}
