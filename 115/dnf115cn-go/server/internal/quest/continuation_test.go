package quest

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"path/filepath"
	"testing"
)

func TestMonsterLevelUpRefreshMakesNextSourceQuestAvailable(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	c, e := catalog.LoadStarter("../../../data/catalog/starter.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	g, e := catalog.LoadGameplay("../../../data/catalog/gameplay.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	q, e := catalog.LoadQuests("../../../data/catalog/quests.json")
	if e != nil {
		t.Fatal(e)
	}
	ctx := context.Background()
	store, e := characters.Open(filepath.Join(t.TempDir(), "q.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer store.Close()
	if e = store.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	if e = store.OpenQuests(ctx); e != nil {
		t.Fatal(e)
	}
	role, e := store.Create(ctx, "QuestTest", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	if e = store.AcceptQuest(ctx, role.ID, 3145, hash, 1); e != nil {
		t.Fatal(e)
	}
	if e = store.ProgressQuest(ctx, role.ID, 3145, hash); e != nil {
		t.Fatal(e)
	}
	reward, e := catalog.QuestRewards(g.Rules["n_quest/questparameter.etc"], q.Quests[3145], 1, 0, 0, g)
	if e != nil {
		t.Fatal(e)
	}
	if _, e = store.FinishQuest(ctx, role.ID, 3145, hash, reward, g.Level); e != nil {
		t.Fatal(e)
	}
	total, _ := store.TotalExperience(ctx, role.ID)
	target := g.ExperienceThresholds[3]
	if _, _, e = store.AddExperience(ctx, role.ID, "monster-level5", target-total, g.Level); e != nil {
		t.Fatal(e)
	}
	s := Session{Catalog: &q, Starter: &c, Gameplay: &g, Store: store, Role: role}
	if _, e = s.Refresh(); e != nil {
		t.Fatal(e)
	}
	if s.Role.Level != 5 {
		t.Fatal("quest session used stale level", s.Role.Level)
	}
	states, e := store.Quests(ctx, role.ID, hash)
	if e != nil {
		t.Fatal(e)
	}
	found := false
	for _, id := range s.Available(states) {
		found = found || id == 4873
	}
	if !found {
		t.Fatal("next PVF quest missing after level5")
	}
}
