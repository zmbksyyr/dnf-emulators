package quest

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"testing"
)

// The current source ships four odyssey guide quests (23116, 23118, 23119,
// 23121) whose only differentiator is the [arad odyssey] grade: job [all],
// no prerequisite group, exposed by an NPC, auto accepted on town entry. They
// are the concrete content the mode gate has to switch on.
func TestCurrentPVFOdysseyGuideQuestsFollowCharacterMode(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	starter, e := catalog.LoadStarter("../../../data/catalog/starter.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	quests, e := catalog.LoadQuests("../../../data/catalog/quests.json")
	if e != nil {
		t.Fatal(e)
	}
	gameplay, e := catalog.LoadGameplay("../../../data/catalog/gameplay.json", hash)
	if e != nil {
		t.Fatal(e)
	}
	guides := map[uint32]uint32{23116: 35, 23118: 38, 23119: 70, 23121: 100}
	for id, level := range guides {
		d := quests.Quests[id]
		if d.Grade != "[arad odyssey]" || d.ExposedByNPC != 1 || d.MinimumLevel != level || len(d.Prerequisites) != 0 || len(d.PrerequisiteGroups) != 0 || len(d.Jobs) != 1 || d.Jobs[0] != "[all]" {
			t.Fatalf("quest %d is not the odyssey guide this gate was written for: %+v", id, d)
		}
	}
	for _, mode := range []byte{characters.CharacterModeOrdinary, characters.CharacterModeOdyssey} {
		session := Session{Catalog: &quests, Gameplay: &gameplay, Starter: &starter, Role: characters.Role{Level: 35, Profession: 0, Mode: mode}}
		offered := map[uint32]bool{}
		for _, id := range session.Available(nil) {
			offered[id] = true
		}
		for id := range guides {
			// Only 23116 is inside the level-35 window used here.
			want := mode == characters.CharacterModeOdyssey && id == 23116
			if offered[id] != want {
				t.Fatalf("mode %d: quest %d offered=%v want %v", mode, id, offered[id], want)
			}
		}
	}
}
