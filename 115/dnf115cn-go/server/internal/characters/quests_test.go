package characters

import (
	"context"
	"dnflocal/internal/catalog"
	"path/filepath"
	"testing"
)

func TestQuestRewardsAtomicAndPersistent(t *testing.T) {
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), "test.sqlite")
	s, e := Open(path, Policy{InitialFatigue: 156, InitialBonusFatigue: 0})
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
	r, e := s.Create(ctx, "RewardTest", 16, make([]byte, 10))
	if e != nil {
		t.Fatal(e)
	}
	src := "test-source"
	q := uint16(3145)
	reward := catalog.QuestReward{Experience: 1200, Gold: 35, Items: []catalog.QuestAward{{Template: 400320513, Amount: 1}}}
	level := func(x uint64) byte {
		if x >= 1000 {
			return 2
		}
		return 1
	}
	if e = s.AcceptQuest(ctx, r.ID, q, src, 1); e != nil {
		t.Fatal(e)
	}
	if _, e = s.FinishQuest(ctx, r.ID, q, src, reward, level); e == nil {
		t.Fatal("incomplete objective awarded")
	}
	if e = s.ProgressQuest(ctx, r.ID, q, src); e != nil {
		t.Fatal(e)
	}
	receipt, e := s.FinishQuest(ctx, r.ID, q, src, reward, level)
	if e != nil || !receipt.Applied || receipt.Level != 2 {
		t.Fatalf("receipt %+v %v", receipt, e)
	}
	again, e := s.FinishQuest(ctx, r.ID, q, src, reward, level)
	if e != nil || again.Applied {
		t.Fatalf("retry %+v %v", again, e)
	}
	xp, _ := s.TotalExperience(ctx, r.ID)
	gold, _ := s.Gold(ctx, r.ID)
	items, _ := s.Items(ctx, r.ID)
	if xp != 1200 || gold != 35 || len(items) != 1 {
		t.Fatalf("duplicate reward xp=%d gold=%d items=%d", xp, gold, len(items))
	}
	s.Close()
	s, e = Open(path, Policy{InitialFatigue: 156, InitialBonusFatigue: 0})
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	qs, e := s.Quests(ctx, r.ID, src)
	if e != nil || len(qs) != 1 || qs[0].Status != "completed" {
		t.Fatalf("reopen %v %v", qs, e)
	}
	if e = s.AcceptQuest(ctx, r.ID, 4873, src, 0); e != nil {
		t.Fatal(e)
	}
	reward.Items[0].Amount = 56
	if _, e = s.FinishQuest(ctx, r.ID, 4873, src, reward, level); e == nil {
		t.Fatal("full bag awarded")
	}
	xp, _ = s.TotalExperience(ctx, r.ID)
	gold, _ = s.Gold(ctx, r.ID)
	items, _ = s.Items(ctx, r.ID)
	if xp != 1200 || gold != 35 || len(items) != 1 {
		t.Fatal("partial reward escaped rollback")
	}
}
