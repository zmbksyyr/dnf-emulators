package catalog

import (
	"dnflocal/internal/pvf"
	"testing"
)

func TestDisjointEquipmentUsesPVFCubeRowAndLevelGroup(t *testing.T) {
	item := Item{ID: 400320513, Kind: "[ring]", Source: Script{Cells: []pvf.Token{
		{Type: 3, Text: "[rarity]"}, {Type: 0, Value: 0},
		{Type: 3, Text: "[minimum level]"}, {Type: 0, Value: 1},
		{Type: 3, Text: "[value]"}, {Type: 0, Value: 432},
	}}}
	rule := Script{Cells: []pvf.Token{
		{Type: 3, Text: "[cube index]"}, {Type: 6, Text: "[no element]"},
		{Type: 0, Value: 3037}, {Type: 0, Value: 3037}, {Type: 0, Value: 3037}, {Type: 0, Value: 3037}, {Type: 0, Value: 3037},
		{Type: 0, Value: 3037}, {Type: 0, Value: 3037}, {Type: 0, Value: 3037}, {Type: 0, Value: 3037}, {Type: 0, Value: 3037},
		{Type: 3, Text: "[/cube index]"},
		{Type: 3, Text: "[disjoint lv group]"}, {Type: 3, Text: "[group]"}, {Type: 0, Value: 0}, {Type: 0, Value: 115},
		{Type: 3, Text: "[cube creation const]"}, {Type: 0, Value: 150}, {Type: 2, Number: 1.12},
		{Type: 2, Number: 1.35}, {Type: 2, Number: .07}, {Type: 2, Number: 1.48}, {Type: 2, Number: 1.8},
		{Type: 2, Number: .7}, {Type: 2, Number: 1.53}, {Type: 2, Number: 1.8}, {Type: 2, Number: 1.8},
		{Type: 3, Text: "[/group]"}, {Type: 3, Text: "[/disjoint lv group]"},
	}}
	g := Gameplay{
		Items: map[uint32]Item{400320513: item},
		Rules: map[string]Script{"etc/disjoint.etc": rule},
	}
	reward, e := g.DisjointEquipment(400320513)
	if e != nil {
		t.Fatal(e)
	}
	if reward.Template != 3037 || reward.Count != 3 {
		t.Fatalf("reward=%+v", reward)
	}
}
