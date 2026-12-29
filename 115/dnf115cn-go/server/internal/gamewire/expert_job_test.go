package gamewire

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/binary"
	"testing"
)

func TestExpertTypeKeepsOffsetAfterWornRows(t *testing.T) {
	for _, name := range []string{"E", "勇士"} {
		b, e := UserInfoBasic(10, name, 11, 0, 20, 0)
		if e != nil {
			t.Fatal(e)
		}
		for _, items := range [][]characters.Item{nil, {{Space: 3, Slot: 12, Template: 101010373}, {Space: 3, Slot: 3, Template: 412500081}}} {
			p, e := BasicWithEquipment(b, name, items)
			if e != nil {
				t.Fatal(e)
			}
			fixed, e := WithExpertJob(p, catalog.ExpertInitial{Type: 4, Experience: 133})
			if e != nil {
				t.Fatal(e)
			}
			raw, _ := characters.EncodeName(name)
			at := 249 + len(raw) + 35*len(items)
			if fixed[at] != 4 || binary.LittleEndian.Uint32(fixed[at+1:]) != 133 || len(fixed) != len(p) || p[at] != 0 {
				t.Fatal("expert byte mismatch")
			}
		}
	}
}
func TestExpertInfoInitialLengthsAndCompletion(t *testing.T) {
	for _, tc := range []struct {
		kind byte
		size int
	}{{0, 2}, {1, 12}, {2, 3}, {3, 10}, {4, 3}} {
		b, e := ExpertJobInfo(catalog.ExpertInitial{Type: tc.kind, Level: 1, Endurance: 300})
		if e != nil || len(b) != tc.size {
			t.Fatal(tc, b, e)
		}
	}
	trees := [2][]Skill{{{ID: 192, Level: 1, Slot: 14}}, {{ID: 192, Level: 1, Slot: 14}}}
	b, e := ExpertQuestFinished(2712, 0, trees)
	if e != nil || len(b) != 21 || b[9] != 20 || b[11] != 1 || b[16] != 1 {
		t.Fatal(b, e)
	}
}
