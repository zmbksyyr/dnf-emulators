package characters

import (
	"context"
	"dnflocal/internal/catalog"
	"path/filepath"
	"testing"
)

func TestQuestRewardUsesSourcedPageAndReplayReceipt(t *testing.T) {
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "quest.sqlite"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	if e = s.OpenQuests(ctx); e != nil {
		t.Fatal(e)
	}
	r, e := s.Create(ctx, "QuestPages", 11, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	if e = s.AcceptQuest(ctx, r.ID, 3169, "fixture", 0); e != nil {
		t.Fatal(e)
	}
	award := catalog.QuestReward{Items: []catalog.QuestAward{{Template: 10164787, Amount: 1, Stackable: true, Kind: "[quest]"}, {Template: 1000, Amount: 3, Stackable: true, Kind: "[material]", StackLimit: 2}}}
	for n := 0; n < 2; n++ {
		receipt, e := s.FinishQuest(ctx, r.ID, 3169, "fixture", award, func(uint64) byte { return 1 })
		if e != nil {
			t.Fatal(e)
		}
		if receipt.Applied != (n == 0) {
			t.Fatal("replayed reward")
		}
	}
	items, e := s.Items(ctx, r.ID)
	if e != nil {
		t.Fatal(e)
	}
	var quest, material uint32
	for _, i := range items {
		if i.Template == 10164787 {
			if i.Slot < 177 || i.Slot > 232 {
				t.Fatal("wrong quest page")
			}
			quest += i.Quantity
		} else {
			if i.Slot < 121 || i.Slot > 176 || i.Quantity > 2 {
				t.Fatal("wrong material page/cap")
			}
			material += i.Quantity
		}
	}
	if quest != 1 || material != 3 {
		t.Fatalf("quantities %d/%d", quest, material)
	}
}
