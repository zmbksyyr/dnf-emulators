package characters

import (
	"context"
	"dnflocal/internal/catalog"
	"testing"
)

func TestExpertRewardMissingMaterialRollsBackProfessionAndSkills(t *testing.T) {
	ctx := context.Background()
	s, r := openVaultStore(t, 8)
	if e := s.OpenQuests(ctx); e != nil {
		t.Fatal(e)
	}
	if e := s.AcceptQuest(ctx, r.ID, 2712, "test-source", 0); e != nil {
		t.Fatal(e)
	}
	state := catalog.ExpertInitial{Type: 4, Level: 1, Skills: []catalog.Skill{{ID: 192, Level: 1}}}
	if _, e := s.FinishQuest(ctx, r.ID, 2712, "test-source", catalog.QuestReward{Expert: &state}, func(uint64) byte { return 20 }, catalog.QuestMaterial{Template: 3037, Amount: 100}); e == nil {
		t.Fatal("missing material accepted")
	}
	got, e := s.ExpertJob(ctx, r.ID)
	if e != nil || got.Type != 0 {
		t.Fatal(got, e)
	}
	learned, e := s.LoadLearnedSkills(ctx, r.ID, "test-source")
	if e != nil || len(learned[0])+len(learned[1]) != 0 {
		t.Fatal("skill leaked", learned, e)
	}
}
