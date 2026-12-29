package catalog

import "testing"

func TestCurrentPVFSkillGrantsAreCumulative(t *testing.T) {
	g, e := LoadGameplay("../../../data/catalog/gameplay.json", "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07")
	if e != nil {
		t.Fatal(e)
	}
	for level, want := range map[byte]uint16{1: 0, 2: 30, 4: 90, 5: 120} {
		got, e := g.LevelSP(level)
		if e != nil || got != want {
			t.Fatal(level, got, want, e)
		}
	}
}
func TestClearExperienceReadsPairsInsteadOfSentinelAsNextLevel(t *testing.T) {
	g, e := LoadGameplay("../../../data/catalog/gameplay.json", "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07")
	if e != nil {
		t.Fatal(e)
	}
	for basis, want := range map[int32]uint32{1: 129, 2: 129, 3: 163, 4: 243} {
		got, e := g.ClearExperience(Dungeon{Basis: basis})
		if e != nil || got != want {
			t.Fatal(basis, got, want, e)
		}
	}
}
