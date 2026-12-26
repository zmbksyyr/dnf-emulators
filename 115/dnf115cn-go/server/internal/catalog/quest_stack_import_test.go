package catalog

import (
	"dnflocal/internal/pvf"
	"reflect"
	"testing"
)

func TestQuestRewardHeadsAreNotAmountsOrJobNumbers(t *testing.T) {
	cells := []pvf.Token{{Type: 0, Value: 10164787}, {Type: 0, Value: 1}, {Type: 0, Value: 999}, {Type: 6, Text: "[job]"}, {Type: 0, Value: 11}, {Type: 0, Value: 5}, {Type: 0, Value: 2}, {Type: 0, Value: 0}, {Type: 0, Value: 50}}
	ids, e := questRewardIDs(cells)
	if e != nil || !reflect.DeepEqual(ids, []uint32{10164787, 999}) {
		t.Fatal(ids, e)
	}
	for _, bad := range [][]pvf.Token{cells[:1], {{Type: 0, Value: 99}, {Type: 6, Text: "[job]"}, {Type: 0, Value: 1}}, {{Type: 0, Value: 1}, {Type: 0, Value: -1}}} {
		if _, e = questRewardIDs(bad); e == nil {
			t.Fatal("malformed tuple accepted")
		}
	}
}
