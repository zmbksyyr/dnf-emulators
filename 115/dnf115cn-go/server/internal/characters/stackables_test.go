package characters

import (
	"context"
	"dnflocal/internal/catalog"
	"path/filepath"
	"testing"
)

func TestSourceStackLimitPickupAndQuestReceipt(t *testing.T) {
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "stack.sqlite"), Policy{InitialFatigue: 156, InitialBonusFatigue: 0})
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	s.OpenGameplay(ctx)
	s.OpenQuests(ctx)
	r, e := s.Create(ctx, "StackTest", 16, make([]byte, 10))
	if e != nil {
		t.Fatal(e)
	}
	for _, origin := range []string{"one", "one", "two", "three"} {
		if _, e = s.CollectStackable(ctx, r.ID, origin, 1000, 2); e != nil {
			t.Fatal(e)
		}
	}
	items, e := s.Items(ctx, r.ID)
	if e != nil || len(items) != 2 || items[0].Quantity != 2 || items[1].Quantity != 1 {
		t.Fatalf("stack/pickup idempotency %v %v", items, e)
	}
	if e = s.AcceptQuest(ctx, r.ID, 3145, "source", 0); e != nil {
		t.Fatal(e)
	}
	award := catalog.QuestReward{Items: []catalog.QuestAward{{Template: 1000, Amount: 2, StackLimit: 2}}}
	level := func(uint64) byte { return 1 }
	if _, e = s.FinishQuest(ctx, r.ID, 3145, "source", award, level); e != nil {
		t.Fatal(e)
	}
	if _, e = s.FinishQuest(ctx, r.ID, 3145, "source", award, level); e != nil {
		t.Fatal(e)
	}
	items, e = s.Items(ctx, r.ID)
	var count uint32
	for _, i := range items {
		count += i.Quantity
		if i.Quantity > 2 || i.Slot < 65 {
			t.Fatal("wrong bag or source limit")
		}
	}
	if e != nil || count != 5 {
		t.Fatalf("stack reward duplicated %d %v", count, e)
	}
}
