package tutorial

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/pvf"
	"encoding/binary"
	"testing"
)

// DeathPackets must skip the monster gold channel when the dungeon script
// declares [exclude gold drop]. The rule vector is self-contained: gold
// probability is 10000 with neutral type/difficulty/party bonuses, so the
// control run always lands a 100 gold scene drop and the flagged run lands
// none. Item channels stay at rate 0 and never reach the item pool.
func TestDeathPacketsRespectsExcludeGoldDrop(t *testing.T) {
	tag := func(s string) pvf.Token { return pvf.Token{Type: 3, Text: s} }
	ints := func(vals ...int32) []pvf.Token {
		out := make([]pvf.Token, 0, len(vals))
		for _, v := range vals {
			out = append(out, pvf.Token{Type: 0, Value: v})
		}
		return out
	}
	ones := func(n int) []pvf.Token {
		out := make([]pvf.Token, 0, n)
		for i := 0; i < n; i++ {
			out = append(out, pvf.Token{Type: 2, Number: 1})
		}
		return out
	}
	var monseter []pvf.Token
	monseter = append(monseter, tag("[drop prob]"))
	monseter = append(monseter, ints(1, 200, 10000, 0, 0, 0, 0)...)
	monseter = append(monseter, tag("[basis of rarity dicision]"))
	monseter = append(monseter, ints(1000000, 1000000, 1000000, 1000000, 1000000, 1000000, 1000000, 1000000, 1000000)...)
	monseter = append(monseter, tag("[monster type drop bonusrate]"))
	monseter = append(monseter, ones(20)...)
	monseter = append(monseter, tag("[dungeon difficulty drop bonusrate]"))
	monseter = append(monseter, ones(25)...)
	monseter = append(monseter, tag("[item drop ref table]"))
	monseter = append(monseter, ints(1, 0, 3)...)
	monseter = append(monseter, tag("[party member drop bonusrate]"))
	monseter = append(monseter, ones(20)...)

	var common []pvf.Token
	common = append(common, tag("[gold drop ref table]"))
	// Old 1.1.0 gold rows carry min/max bounds >=1; 100/100 fixes the
	// ordinary range to 100 so the exclude-gold regression stays deterministic.
	common = append(common, ints(10, 100, 100)...)

	g := &catalog.Gameplay{
		Rules: map[string]catalog.Script{
			"etc/itemdropinfo_monseter.etc": {Path: "etc/itemdropinfo_monseter.etc", Cells: monseter},
			"etc/itemdropinfo_common.etc":   {Path: "etc/itemdropinfo_common.etc", Cells: common},
		},
		Items:    map[uint32]catalog.Item{},
		Monsters: map[uint32]catalog.MonsterDefinition{},
	}
	monster := catalog.Monster{Template: 500, Level: 10, Rank: 1}
	request := make([]byte, 6)
	run := func(exclude bool) *Session {
		s := &Session{
			Normal:   true,
			Actor:    7,
			Room:     catalog.Room{ID: 77, Monsters: []catalog.Monster{{}, {}, {}, {}, {}, monster}},
			Gameplay: g,
			Dungeon:  catalog.Dungeon{ID: 88, ExcludeGoldDrop: exclude},
		}
		binary.LittleEndian.PutUint16(request[4:], s.Actor)
		packets, err := s.DeathPackets(4101, request, nil)
		if err != nil {
			t.Fatal(exclude, err)
		}
		if len(packets) != 2 || packets[0].ID != 39 || packets[1].ID != 38 {
			t.Fatalf("exclude=%v packet order = %+v", exclude, packets)
		}
		return s
	}

	control := run(false)
	if len(control.Drops) != 1 {
		t.Fatalf("control drops = %+v, want one gold drop", control.Drops)
	}
	for _, drop := range control.Drops {
		if drop.Gold != 100 || drop.Map != 77 {
			t.Fatalf("control drop = %+v, want gold 100 on map 77", drop)
		}
	}
	if excluded := run(true); len(excluded.Drops) != 0 {
		t.Fatalf("[exclude gold drop] still produced drops: %+v", excluded.Drops)
	}
}
