package tutorial

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/pvf"
	"encoding/binary"
	"testing"
)

type tutorialZeroRandom struct{ calls []int64 }

func (r *tutorialZeroRandom) NextInt(max int64) (int64, error) {
	r.calls = append(r.calls, max)
	return 0, nil
}

func tutorialTag(s string) pvf.Token { return pvf.Token{Type: 3, Text: s} }

func tutorialInts(vals ...int32) []pvf.Token {
	out := make([]pvf.Token, 0, len(vals))
	for _, v := range vals {
		out = append(out, pvf.Token{Type: 0, Value: v})
	}
	return out
}

func tutorialOnes(n int) []pvf.Token {
	out := make([]pvf.Token, 0, n)
	for i := 0; i < n; i++ {
		out = append(out, pvf.Token{Type: 2, Number: 1})
	}
	return out
}

func tutorialOrdinaryGameplay(rates [][7]int32) *catalog.Gameplay {
	var mon []pvf.Token
	mon = append(mon, tutorialTag("[drop prob]"))
	for _, row := range rates {
		mon = append(mon, tutorialInts(row[:]...)...)
	}
	mon = append(mon, tutorialTag("[basis of rarity dicision]"))
	mon = append(mon, tutorialInts(700000, 964900, 990000, 1000000, 1000001, 1000002, 1000003, 1000004, 1000005)...)
	mon = append(mon, tutorialTag("[monster type drop bonusrate]"))
	mon = append(mon, tutorialOnes(20)...)
	mon = append(mon, tutorialTag("[dungeon difficulty drop bonusrate]"))
	mon = append(mon, tutorialOnes(25)...)
	mon = append(mon, tutorialTag("[item drop ref table]"))
	mon = append(mon, tutorialInts(5, 3, 3)...)

	var common []pvf.Token
	common = append(common, tutorialTag("[gold drop ref table]"))
	common = append(common, tutorialInts(1, 50, 50)...)

	return &catalog.Gameplay{
		Rules: map[string]catalog.Script{
			"etc/itemdropinfo_monseter.etc": {Path: "etc/itemdropinfo_monseter.etc", Cells: mon},
			"etc/itemdropinfo_common.etc":   {Path: "etc/itemdropinfo_common.etc", Cells: common},
		},
		Items: map[uint32]catalog.Item{
			777:  {ID: 777, Kind: "[weapon]"},
			1001: {ID: 1001, Kind: "[weapon]"},
			1002: {ID: 1002, Kind: "[weapon]"},
			2001: {ID: 2001, Kind: "[material]", Stackable: true, StackLimit: 1000},
		},
		Monsters: map[uint32]catalog.MonsterDefinition{},
	}
}

// DeathPackets is the public settlement entry point. This fixed-random test
// runs a normal monster whose legacy def.Drops still contains two 100%-rate
// rows while the authoritative [item] block lives in DropSources.Monsters.
// Old 1.1.0 consumes [item] exactly once through DropSources.Monsters, so the
// entry must emit standard pool item 2001, gold 50 and weighted direct item
// 1001 exactly once each; legacy def.Drops must not add 1001/1002 again.
func TestDeathPacketsOrdinaryItemDirectDropSettledOnce(t *testing.T) {
	g := tutorialOrdinaryGameplay([][7]int32{{1, 200, 10000, 10000, 0, 0, 0}})
	g.DropCandidates = []catalog.DropCandidate{
		{ID: 2001, Weight: 5, MinimumLevel: 5, Rarity: 0, Stackable: true},
	}
	g.Monsters[500] = catalog.MonsterDefinition{
		ID: 500,
		Drops: []catalog.DirectDrop{
			{Item: 1001, Rate: 10000},
			{Item: 1002, Rate: 10000},
		},
	}
	g.DropSources = &catalog.OrdinaryDropSources{
		Monsters: map[uint32][]catalog.OrdinaryWeightedDrop{
			500: {{Item: 1001, Weight: 1}, {Item: 1002, Weight: 1}},
		},
	}
	rng := &tutorialZeroRandom{}
	s := &Session{
		Normal:     true,
		Actor:      7,
		Room:       catalog.Room{ID: 77, Monsters: []catalog.Monster{{}, {}, {}, {}, {}, {Template: 500, Level: 5, Rank: 0}}},
		Gameplay:   g,
		Dungeon:    catalog.Dungeon{ID: 88},
		dropRandom: rng,
	}
	request := make([]byte, 6)
	binary.LittleEndian.PutUint16(request[4:], s.Actor)
	packets, err := s.DeathPackets(4101, request, nil)
	if err != nil {
		t.Fatal(err)
	}
	if len(packets) != 2 || packets[0].ID != 39 || packets[1].ID != 38 {
		t.Fatalf("packet order=%+v", packets)
	}
	if len(s.Drops) != 3 {
		t.Fatalf("scene drop count=%d drops=%+v want 3 (gold+standard+one direct)", len(s.Drops), s.Drops)
	}
	counts := map[uint32]int{}
	gold := uint32(0)
	for _, drop := range s.Drops {
		if drop.Map != 77 {
			t.Fatalf("drop map=%d want 77", drop.Map)
		}
		if drop.Gold > 0 {
			gold += drop.Gold
			continue
		}
		counts[drop.Template]++
	}
	if gold != 50 {
		t.Fatalf("gold=%d want 50", gold)
	}
	wantCounts := map[uint32]int{2001: 1, 1001: 1}
	for id, want := range wantCounts {
		if counts[id] != want {
			t.Fatalf("template %d count=%d want %d (all=%v)", id, counts[id], want, counts)
		}
	}
	if counts[1002] != 0 {
		t.Fatalf("unselected direct pool item 1002 was emitted: %v", counts)
	}
	if len(rng.calls) != 8 {
		t.Fatalf("random calls=%v want 8 fixed calls", rng.calls)
	}
}

// The tutorial special drop path stays intact: TutorialItem is emitted once
// from the special action and the legacy def.Drops list is never independently
// rolled at DeathPackets.
func TestDeathPacketsTutorialSpecialItemRegression(t *testing.T) {
	g := tutorialOrdinaryGameplay([][7]int32{{1, 200, 0, 0, 0, 0, 0}})
	g.Monsters[501] = catalog.MonsterDefinition{
		ID:           501,
		TutorialItem: 777,
		Drops:        []catalog.DirectDrop{{Item: 1001, Rate: 10000}},
	}
	s := &Session{
		Normal:     true,
		Actor:      7,
		Room:       catalog.Room{ID: 77, Monsters: []catalog.Monster{{}, {}, {}, {}, {}, {Template: 501, Level: 5, Rank: 0}}},
		Gameplay:   g,
		Dungeon:    catalog.Dungeon{ID: 88},
		dropRandom: &tutorialZeroRandom{},
	}
	request := make([]byte, 6)
	binary.LittleEndian.PutUint16(request[4:], s.Actor)
	packets, err := s.DeathPackets(4101, request, nil)
	if err != nil {
		t.Fatal(err)
	}
	if len(packets) != 2 || packets[1].ID != 38 {
		t.Fatalf("packets=%+v", packets)
	}
	if len(s.Drops) != 1 {
		t.Fatalf("tutorial drops=%+v want one special item", s.Drops)
	}
	for _, drop := range s.Drops {
		if drop.Template != 777 || drop.Gold != 0 {
			t.Fatalf("tutorial drop=%+v want item 777", drop)
		}
	}
}
