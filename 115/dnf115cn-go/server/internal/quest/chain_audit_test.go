package quest

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"testing"
)

func TestCurrentRole10ChainEvidence(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	c, e := catalog.LoadStarter("../../../data/catalog/starter.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	g, e := catalog.LoadGameplay("../../../data/catalog/gameplay-quest-v105.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	q, e := catalog.LoadQuests("../../../data/catalog/quests.json")
	if e != nil {
		t.Fatal(e)
	}
	// Role10 is a captured test fixture, not a runtime per-character branch.
	s := Session{Starter: &c, Gameplay: &g, Catalog: &q, Role: characters.Role{ID: 10, Profession: 11, Growth: 5, Level: 16}}
	var states []characters.QuestState
	for _, id := range []uint16{3145, 3146, 3147, 3148, 3149, 3150, 3151, 3154, 3155, 3156, 3160, 3168, 4873, 21094, 21650, 21651, 21652} {
		states = append(states, characters.QuestState{ID: id, Status: "completed"})
	}
	for _, id := range s.Available(states) {
		d := q.Quests[id]
		reward, err := s.reward(d)
		t.Logf("available=%d kind=%s objective=%v reward=%+v error=%v path=%s", id, d.Kind, objective(d), reward, err, d.Script.Path)
		if id == 3169 && err != nil {
			t.Errorf("next story reward unresolved: %v", err)
		}
	}
	found := false
	for _, id := range s.Available(states) {
		found = found || id == 3169
	}
	if !found {
		t.Fatal("source successor3169 missing")
	}
}
