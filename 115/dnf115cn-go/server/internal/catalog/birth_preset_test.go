package catalog

import (
	"dnflocal/internal/pvf"
	"encoding/hex"
	"testing"
)

func TestCreationPresetRetainsExplicitEarlyGrantWithoutAdvancingRole(t *testing.T) {
	p := Profession{
		SkillDefinitions: map[uint16]Script{36: {Cells: []pvf.Token{
			{Type: 3, Text: "[growtype maximum level]"}, {Type: 0, Value: 1},
			{Type: 3, Text: "[required level]"}, {Type: 0, Value: 1},
			{Type: 3, Text: "[type]"}, {Type: 6, Text: "[passive]"},
		}}},
		Branches: []InitialBranch{{Index: 0}, {Index: 1, Skills: []Skill{{ID: 36, Level: 1, Condition: 1}, {ID: 79, Level: 1, Condition: 15}}}},
	}
	options, _ := hex.DecodeString("00000000ff00010000000000")
	got, e := p.CreationPreset(options, 1)
	if e != nil {
		t.Fatal(e)
	}
	if got.Index != 1 || len(got.Skills) != 1 || got.Skills[0].ID != 36 {
		t.Fatal("source preset or level condition lost")
	}
	// The caller keeps the profession and formal advancement independent;
	// this source projection has no permission to rewrite either.
	if len(p.Branches[1].Skills) != 2 {
		t.Fatal("projection mutated source")
	}
}

func TestCreationPresetKeepsEveryReachedGrowthGrant(t *testing.T) {
	p := Profession{
		Skills: []Skill{{ID: 179, Level: 7, Condition: 1}, {ID: 169, Level: 1, Condition: 1}},
		Branches: []InitialBranch{
			{Index: 0},
			{Index: 1, Skills: []Skill{
				{ID: 501, Level: 1, Condition: 1},
				{ID: 4, Level: 1, Condition: 1},
				{ID: 65, Level: 1, Condition: 10},
			}},
		},
	}
	options, _ := hex.DecodeString("00000000ff00010000000000")
	got, err := p.CreationPreset(options, 1)
	if err != nil {
		t.Fatal(err)
	}
	if got.Index != 1 || len(got.Skills) != 2 || got.Skills[0].ID != 501 || got.Skills[1].ID != 4 {
		t.Fatalf("growth grants filtered by non-source rule: %+v", got.Skills)
	}
	if len(p.Skills) != 2 || len(p.Branches[1].Skills) != 3 {
		t.Fatal("source grant projection mutated source")
	}
}
