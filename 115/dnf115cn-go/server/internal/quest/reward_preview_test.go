package quest

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"path/filepath"
	"testing"
)

func TestCompletedStoryPreviewUsesSourceAndNeverGrantsXP(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	q, e := catalog.LoadQuests("../../../data/catalog/quests.json")
	if e != nil {
		t.Fatal(e)
	}
	g, e := catalog.LoadGameplay("../../../data/catalog/gameplay-quest-v113.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	s, e := characters.Open(filepath.Join(t.TempDir(), "preview.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	ctx := context.Background()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	if e = s.OpenQuests(ctx); e != nil {
		t.Fatal(e)
	}
	r, e := s.Create(ctx, "Preview", 11, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	r.Level = 20
	if _, _, e = s.AddExperience(ctx, r.ID, "fixture", g.ExperienceForLevel(20), g.Level); e != nil {
		t.Fatal(e)
	}
	session := Session{Store: s, Role: r, Catalog: &q, Gameplay: &g}
	if e = s.AcceptQuest(ctx, r.ID, 3189, hash, 1); e != nil {
		t.Fatal(e)
	}
	if n, e := session.CompletionExperience(3189); e != nil || n != 0 {
		t.Fatal(n, e)
	}
	if e = s.ProgressQuest(ctx, r.ID, 3189, hash); e != nil {
		t.Fatal(e)
	}
	before, e := s.TotalExperience(ctx, r.ID)
	if e != nil {
		t.Fatal(e)
	}
	for i := 0; i < 2; i++ {
		n, e := session.CompletionExperience(3189)
		if e != nil || n != 155600 {
			t.Fatal(n, e)
		}
	}
	after, e := s.TotalExperience(ctx, r.ID)
	if e != nil || before != after {
		t.Fatal("preview granted XP", before, after, e)
	}
	reward, e := session.reward(q.Quests[3189])
	if e != nil {
		t.Fatal(e)
	}
	if _, e = s.FinishQuest(ctx, r.ID, 3189, hash, reward, g.Level); e != nil {
		t.Fatal(e)
	}
	after, e = s.TotalExperience(ctx, r.ID)
	if e != nil || after != before+155600 {
		t.Fatal("actual grant", after, e)
	}
	if n, e := session.CompletionExperience(3189); e != nil || n != 0 {
		t.Fatal("completed reward re-previewed", n, e)
	}
}
