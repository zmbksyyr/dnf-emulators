package quest

import (
	"dfolan/internal/catalog"
	"dfolan/internal/catalog/pvf"
	"testing"
)

// The four [expert job] transfer quests are the whole point of this file. They
// were invisible to players for one reason only: rewardUsable rejected the
// unknown [reward type] and InitialProgress could not decode a [seeking]
// objective that no monster drops feed. Vectors below are read from the
// hash-pinned historical catalog, not hand-written, so they fail the day the
// source changes shape.

var expertJobSource = map[uint32]uint32{
	2702: 1, // normal_60_Expert_job_enchanter_2.qst   附魔师
	2708: 2, // normal_60_Expert_job_archemist_2.qst  炼金术师
	2710: 3, // normal_60_Expert_job_disjointer_2.qst 分解师
	2712: 4, // normal_60_Expert_job_doll_2.qst       人偶师
}

func TestExpertJobTransferQuestsSettle(t *testing.T) {
	c := loadQuestCatalog(t)
	x := BuildIndex(c)
	for id, wantJob := range expertJobSource {
		d, e := c.Definition(id)
		if e != nil {
			t.Fatalf("quest %d: %v", id, e)
		}
		need, ok := ExpertJobTransferObjective(d)
		if !ok {
			t.Fatalf("quest %d: delivery objective rejected: %v", id, d.Pending)
		}
		if len(need) != 1 || need[0].Template != 3037 || need[0].Amount != 100 {
			t.Fatalf("quest %d: objective = %+v, want 3037x100", id, need)
		}
		job, ok := ExpertJobReward(d)
		if !ok || job != wantJob {
			t.Fatalf("quest %d: expert job reward = %d/%v, want %d/true", id, job, ok, wantJob)
		}
		initial, model, e := InitialProgress(d)
		if e != nil || initial != 1 || model != ExpertJobDelivery {
			t.Fatalf("quest %d: InitialProgress = %d/%q/%v, want 1/%q/nil", id, initial, model, e, ExpertJobDelivery)
		}
		// rewardUsable alone is not "the player can use it". Available() gates on
		// four entry flags plus the level window, and [exception filter] character
		// is not modelled by the server at all, so assert the real gate: a quest
		// that decodes but still cannot be offered is a quest nobody can see.
		en := x.Entries[id]
		if en == nil {
			t.Fatalf("quest %d: missing from index", id)
		}
		if !en.Implemented || !en.RewardUsable || !en.GrowUsable || !en.TargetUsable {
			t.Fatalf("quest %d not offerable: implemented=%v reward=%v grow=%v target=%v",
				id, en.Implemented, en.RewardUsable, en.GrowUsable, en.TargetUsable)
		}
		if en.MinimumLevel > 20 || en.MaximumLevel < 95 {
			t.Fatalf("quest %d: level window %d..%d excludes a level-20..95 character", id, en.MinimumLevel, en.MaximumLevel)
		}
		if !jobAllowed(en.Jobs, "[all]") || !targetCharacterAllowed(en.TargetCharacters, "[all]", 0, 0) {
			t.Fatalf("quest %d: job/target gate rejects an otherwise eligible character: jobs=%v target=%v", id, en.Jobs, en.TargetCharacters)
		}
		if en.Model != ExpertJobDelivery || len(en.Delivery) != 1 || en.Delivery[0].Template != 3037 {
			t.Fatalf("quest %d: entry model=%q delivery=%+v", id, en.Model, en.Delivery)
		}
		// The four are one choice: each must list the other three professions'
		// transfer quests among its [collision quest] peers, otherwise the
		// available list would offer a second 副职业 to a character that already
		// picked one. Peer counts differ by source (2710 carries 12, the others
		// 11), so the invariant is membership, not length.
		for other := range expertJobSource {
			if other == id {
				continue
			}
			found := false
			for _, c := range d.Collisions {
				if c == other {
					found = true
					break
				}
			}
			if !found {
				t.Fatalf("quest %d does not collide with %d: %v", id, other, d.Collisions)
			}
		}
	}
}

// TestExpertJobDeliveryCensusBoundsTheUnlock pins that only these four quests
// newly become offerable. Eleven further [seeking] quests share the same
// delivery shape while paying [item]; unlocking those needs its own evidence,
// so a census jump is a review signal, not something to auto-adopt.
func TestExpertJobDeliveryCensusBoundsTheUnlock(t *testing.T) {
	c := loadQuestCatalog(t)
	var got []uint32
	for id, d := range c.Quests {
		if _, ok := ExpertJobTransferObjective(d); ok {
			got = append(got, id)
		}
	}
	if len(got) != len(expertJobSource) {
		t.Fatalf("delivery decoders matched %v, want exactly the four transfer quests", got)
	}
	for _, id := range got {
		if _, ok := expertJobSource[id]; !ok {
			t.Fatalf("quest %d unexpectedly decodes as an expert-job delivery", id)
		}
	}
}

// The epic seeking path must keep rejecting the delivery shape: it derives its
// items from [monster reward item] rows, and accepting a quest with none would
// settle on items no source rule ever awards.
func TestSeekingObjectiveRejectsDeliveryShape(t *testing.T) {
	c := loadQuestCatalog(t)
	for id := range expertJobSource {
		d, e := c.Definition(id)
		if e != nil {
			t.Fatal(e)
		}
		if _, ok := SeekingObjective(d); ok {
			t.Fatalf("quest %d: epic seeking decoder accepted a monster-row-less delivery quest", id)
		}
	}
}

func TestExpertJobRewardRejectsNonSourceShapes(t *testing.T) {
	header := []pvf.Token{{Type: 3, Text: "[reward type]"}, {Type: 6, Text: "[expert job]"}, {Type: 3, Text: "[reward int data]"}}
	cases := []struct {
		name  string
		cells []pvf.Token
	}{
		{"item tuple", append(append([]pvf.Token{}, header...), pvf.Token{Type: 0, Value: 3}, pvf.Token{Type: 0, Value: 1})},
		{"zero profession", append(append([]pvf.Token{}, header...), pvf.Token{Type: 0, Value: 0})},
		{"missing scalar", append([]pvf.Token{}, header...)},
		{"other reward type", []pvf.Token{{Type: 3, Text: "[reward type]"}, {Type: 6, Text: "[item]"}, {Type: 3, Text: "[reward int data]"}, {Type: 0, Value: 3}}},
	}
	for _, tc := range cases {
		if job, ok := ExpertJobReward(catalog.QuestDefinition{Script: catalog.ScriptRecord{Cells: tc.cells}}); ok {
			t.Fatalf("%s: accepted with profession %d", tc.name, job)
		}
	}
}
