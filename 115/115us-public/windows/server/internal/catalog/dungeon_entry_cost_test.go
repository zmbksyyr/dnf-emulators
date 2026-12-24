package catalog

import (
	"dfolan/internal/catalog/pvf"
	"reflect"
	"testing"
)

func TestDungeonEntryCostsNativeForms(t *testing.T) {
	tag := func(s string) pvf.Token { return pvf.Token{Type: 3, Text: s} }
	n := func(v int32) pvf.Token { return pvf.Token{Value: v} }
	cells := []pvf.Token{tag("[required item]"), n(10401345), n(1), n(1), tag("[/required item]")}
	costs, err := DungeonEntryCosts(DungeonDefinition{Script: ScriptRecord{Cells: cells}})
	if err != nil || !reflect.DeepEqual(costs, []DungeonEntryCost{{10401345, 1, true}}) {
		t.Fatalf("%v %v", costs, err)
	}
	cells = []pvf.Token{tag("[required item with trans]"), tag("[cost]"), tag("[default]"), n(10419203), n(3), tag("[/cost]"), tag("[cost]"), tag("[default]"), n(10362429), n(750), tag("[/cost]"), tag("[/required item with trans]")}
	for _, price := range []int32{750, 19} {
		cells[9] = n(price)
		got, e := DungeonEntryCosts(DungeonDefinition{Script: ScriptRecord{Cells: cells}})
		if e != nil || len(got) != 2 || got[1].Count != uint32(price) {
			t.Fatalf("source change ignored: %v %v", got, e)
		}
	}
	cells[9] = n(-1)
	if _, err = DungeonEntryCosts(DungeonDefinition{Script: ScriptRecord{Cells: cells}}); err == nil {
		t.Fatal("invalid cost accepted")
	}
	if got, e := DungeonEntryCosts(DungeonDefinition{}); e != nil || len(got) != 0 {
		t.Fatal("free dungeon changed")
	}
}

func TestDungeonEntryCostsMalformedFailsClosed(t *testing.T) {
	for _, cells := range [][]pvf.Token{
		{{Type: 3, Text: "[required item]"}, {Value: 5}},
		{{Type: 3, Text: "[required item with trans]"}},
		{{Type: 3, Text: "[required item with trans]"}, {Type: 3, Text: "[/required item with trans]"}},
	} {
		if _, err := DungeonEntryCosts(DungeonDefinition{Script: ScriptRecord{Cells: cells}}); err == nil {
			t.Fatalf("accepted %v", cells)
		}
	}
}
