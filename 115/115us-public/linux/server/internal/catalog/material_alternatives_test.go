package catalog

import (
	"dfolan/internal/catalog/pvf"
	"reflect"
	"testing"
)

func TestMaterialAlternativesFollowSourceAndDirection(t *testing.T) {
	c := LootCatalog{Items: map[uint32]LootItem{}}
	for _, id := range []uint32{81, 82, 83} {
		c.Items[id] = LootItem{Kind: "stackable"}
	}
	for _, alt := range []int32{82, 83} {
		item := c.Items[81]
		item.Script = ScriptRecord{Cells: []pvf.Token{{Type: 3, Text: "[alternative materials]"}, {Type: 0, Value: alt}, {Type: 0, Value: alt}, {Type: 0, Value: 81}}}
		c.Items[81] = item
		got, err := c.AlternativeMaterials(81)
		if err != nil || !reflect.DeepEqual(got, []uint32{uint32(alt)}) {
			t.Fatalf("source alternative %d: %v, %v", alt, got, err)
		}
		if reverse, err := c.AlternativeMaterials(uint32(alt)); err != nil || len(reverse) != 0 {
			t.Fatalf("invented reverse conversion: %v, %v", reverse, err)
		}
	}
	delete(c.Items, 83)
	if _, err := c.AlternativeMaterials(81); err == nil {
		t.Fatal("missing alternative index entry accepted")
	}
}
