package gmrules

import "testing"

func TestMultipleEnabledRulesHaveIndependentCoverage(t *testing.T) {
	a, b := Blank("幽暗密林"), Blank("另一个图")
	a.Mode, b.Mode = ModeSelected, ModeSelected
	a.DungeonIDs = []uint32{3}
	b.DungeonIDs = []uint32{4}
	set := NewSet("test")
	set.Rules = []Rule{a, b}
	matches := set.Impact(Catalog{Dungeons: []CatalogDungeon{{ID: 3}, {ID: 4}}})
	if len(matches) != 2 || matches[0].RuleID != a.ID || matches[1].RuleID != b.ID {
		t.Fatalf("independent coverage: %+v", matches)
	}
	b.DungeonIDs = []uint32{3, 4}
	set.Rules = []Rule{a, b}
	matches = set.Impact(Catalog{Dungeons: []CatalogDungeon{{ID: 3}, {ID: 4}}})
	if len(matches) != 2 || matches[0].RuleID != a.ID {
		t.Fatalf("priority lost: %+v", matches)
	}
	a.ExcludedIDs = []uint32{3}
	set.Rules = []Rule{a, b}
	matches = set.Impact(Catalog{Dungeons: []CatalogDungeon{{ID: 3}, {ID: 4}}})
	if matches[0].RuleID != b.ID {
		t.Fatal("excluded map should fall through to next rule")
	}
}
