package mainmission

import (
	"bytes"
	"encoding/json"
	"reflect"
	"testing"
)

func TestPointRewardUsesSourceAndPreservesSnapshot(t *testing.T) {
	track, err := Parse(nativeTokens(t, "weekly"))
	if err != nil {
		t.Fatal(err)
	}
	// Deliberately change the source rule; execution must follow it.
	track.PointRewards[0].Groups[0].Points = 123
	track.PointRewards[0].Groups[0].Items[0].Count = 7
	state, err := track.ResolvePointReward(Facts{Level: 115})
	if err != nil {
		t.Fatal(err)
	}
	p := Progress{Version: 1, Source: "fixture", Period: "verified-week", Points: 122, PointReward: &state}
	for i := range p.Slots {
		p.Slots[i].MissionID = -1
	}
	if _, _, err = p.ClaimPoints(p.Source, track, 0); err == nil {
		t.Fatal("early point reward claim")
	}
	p.Points++
	next, rewards, err := p.ClaimPoints(p.Source, track, 0)
	if err != nil || len(rewards) != 1 || rewards[0].Count != 7 {
		t.Fatalf("source reward: %v %v", rewards, err)
	}
	if p.PointReward.Claimed[0] || !next.PointReward.Claimed[0] {
		t.Fatal("claim mutated caller snapshot")
	}
	rewards[0].Count = 99
	if track.PointRewards[0].Groups[0].Items[0].Count != 7 {
		t.Fatal("reward intent aliases source")
	}
	_, again, err := next.ClaimPoints(p.Source, track, 0)
	if err != nil || len(again) != 0 {
		t.Fatal("point reward claimed twice")
	}
	raw, err := WriteProgress(nil, next, p.Source, track)
	if err != nil {
		t.Fatal(err)
	}
	loaded, _, err := ReadProgress(raw, p.Source, track)
	if err != nil || !reflect.DeepEqual(loaded, next) {
		t.Fatalf("claim save roundtrip: %v", err)
	}
	_, again, err = loaded.ClaimPoints(p.Source, track, 0)
	if err != nil || len(again) != 0 {
		t.Fatal("reload allowed duplicate claim")
	}
	loaded.PointReward = nil
	if _, _, err = loaded.ClaimPoints(p.Source, track, 0); err == nil {
		t.Fatal("missing assignment treated as unclaimed")
	}
}

func TestPointRewardAmbiguousAppearanceAndCorruptSave(t *testing.T) {
	track, err := Parse(nativeTokens(t, "weekly"))
	if err != nil {
		t.Fatal(err)
	}
	duplicate := track.PointRewards[0]
	duplicate.ID++
	track.PointRewards = append(track.PointRewards, duplicate)
	if _, err = track.ResolvePointReward(Facts{Level: 115}); err == nil {
		t.Fatal("ambiguous appearance selected first row")
	}
	track.PointRewards = track.PointRewards[:1]
	state, err := track.ResolvePointReward(Facts{Level: 115})
	if err != nil {
		t.Fatal(err)
	}
	p := Progress{Version: 1, Source: "fixture", Period: "week", PointReward: &state}
	for i := range p.Slots {
		p.Slots[i].MissionID = -1
	}
	raw, err := WriteProgress(nil, p, p.Source, track)
	if err != nil {
		t.Fatal(err)
	}
	for _, bad := range [][]byte{
		bytes.Replace(raw, []byte(`"claimed":[false]`), []byte(`"claimed":[null]`), 1),
		bytes.Replace(raw, []byte(`"claimed":[false]`), []byte(`"claimed":[]`), 1),
		bytes.Replace(raw, []byte(`"claimed":[false]`), []byte(`"claimed":[true]`), 1),
		bytes.Replace(raw, []byte(`"counters":[0,0,0,0,0,0,0,0]`), []byte(`"counters":[null,0,0,0,0,0,0,0]`), 1),
	} {
		if bytes.Equal(bad, raw) {
			t.Fatal("fixture mutation did not apply")
		}
		if _, _, err = ReadProgress(bad, p.Source, track); err == nil {
			t.Fatalf("corrupt save accepted: %s", bad)
		}
	}
	var fields map[string]json.RawMessage
	if err = json.Unmarshal(raw, &fields); err != nil {
		t.Fatal(err)
	}
	var rewardFields map[string]json.RawMessage
	if err = json.Unmarshal(fields["point_reward"], &rewardFields); err != nil {
		t.Fatal(err)
	}
	rewardFields["future_receipt"] = json.RawMessage(`"preserve"`)
	fields["point_reward"], _ = json.Marshal(rewardFields)
	raw, _ = json.Marshal(fields)
	p.Points = track.MaxPoints
	next, _, err := p.ClaimPoints(p.Source, track, 0)
	if err != nil {
		t.Fatal(err)
	}
	merged, err := WriteProgress(raw, next, p.Source, track)
	if err != nil || !bytes.Contains(merged, []byte(`"future_receipt":"preserve"`)) {
		t.Fatalf("newer reward field lost: %v", err)
	}
}

func TestSaveRequiresExplicitRolloverAndUnknownSlotMigration(t *testing.T) {
	track, err := Parse(nativeTokens(t, "weekly"))
	if err != nil {
		t.Fatal(err)
	}
	p := Progress{Version: 1, Source: "fixture", Period: "old-week"}
	for i := range p.Slots {
		p.Slots[i].MissionID = -1
	}
	raw, err := WriteProgress(nil, p, p.Source, track)
	if err != nil {
		t.Fatal(err)
	}
	next := p
	next.Period = "new-week"
	if _, err = WriteProgress(raw, next, p.Source, track); err == nil {
		t.Fatal("implicit period rollover")
	}
	raw = bytes.Replace(raw, []byte(`"mission_id":-1`), []byte(`"future_slot_receipt":"keep","mission_id":-1`), 1)
	next = p
	next.Slots[0].MissionID = 0
	if _, err = WriteProgress(raw, next, p.Source, track); err == nil {
		t.Fatal("unknown slot fields transferred to new mission")
	}
	if _, err = WriteProgress(raw, p, p.Source, track); err != nil {
		t.Fatal("unchanged compatible save rejected", err)
	}
}
