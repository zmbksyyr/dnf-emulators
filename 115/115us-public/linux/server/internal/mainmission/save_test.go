package mainmission

import (
	"bytes"
	"encoding/json"
	"testing"
)

func TestMainMissionSaveCompatibility(t *testing.T) {
	track, err := Parse(nativeTokens(t, "weekly"))
	if err != nil {
		t.Fatal(err)
	}
	p := Progress{Version: 1, Source: "fixture-source", Period: "verified-period"}
	for i := range p.Slots {
		p.Slots[i].MissionID = -1
	}
	p.Slots[0].MissionID = 0 // zero is a valid native weekly mission ID
	raw, err := WriteProgress(nil, p, p.Source, track)
	if err != nil {
		t.Fatal(err)
	}
	var fields map[string]json.RawMessage
	if err = json.Unmarshal(raw, &fields); err != nil {
		t.Fatal(err)
	}
	fields["future_account_field"] = json.RawMessage(`{"value":7}`)
	var slots []map[string]json.RawMessage
	if err = json.Unmarshal(fields["slots"], &slots); err != nil {
		t.Fatal(err)
	}
	slots[0]["future_slot_field"] = json.RawMessage(`"keep"`)
	fields["slots"], _ = json.Marshal(slots)
	raw, _ = json.Marshal(fields)
	before := bytes.Clone(raw)
	decoded, present, err := ReadProgress(raw, p.Source, track)
	if err != nil || !present || decoded != p {
		t.Fatalf("save roundtrip: %v, %v", present, err)
	}
	m, _ := track.Mission(0)
	decoded.Slots[0], err = decoded.Slots[0].Advance(m, 0, 1)
	if err != nil {
		t.Fatal(err)
	}
	next, err := WriteProgress(raw, decoded, p.Source, track)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(raw, before) || !bytes.Contains(next, []byte(`"future_account_field":{"value":7}`)) || !bytes.Contains(next, []byte(`"future_slot_field":"keep"`)) {
		t.Fatal("compatible save fields/input destroyed")
	}
	if _, present, err := ReadProgress(nil, p.Source, track); present || err != nil {
		t.Fatal("absent save was not distinguished")
	}
	if _, _, err = ReadProgress(next, "changed-source", track); err == nil {
		t.Fatal("source mismatch reset player progress")
	}
}

func TestMainMissionRejectsTruncatedAndFutureSave(t *testing.T) {
	track, err := Parse(nativeTokens(t, "daily"))
	if err != nil {
		t.Fatal(err)
	}
	p := Progress{Version: 1, Source: "fixture", Period: "day"}
	for i := range p.Slots {
		p.Slots[i].MissionID = -1
	}
	raw, err := WriteProgress(nil, p, p.Source, track)
	if err != nil {
		t.Fatal(err)
	}
	for _, bad := range [][]byte{
		[]byte(`null`), []byte(`{}`), []byte(`[]`),
		bytes.Replace(raw, []byte(`"version":1`), []byte(`"version":2`), 1),
		bytes.Replace(raw, []byte(`"mission_id":-1`), []byte(`"mission_id":999999`), 1),
		bytes.Replace(raw, []byte(`"counters":[0,0,0,0,0,0,0,0]`), []byte(`"counters":[0]`), 1),
		bytes.Replace(raw, []byte(`"claimed":false`), []byte(`"claimed":null`), 1),
	} {
		if _, _, err := ReadProgress(bad, p.Source, track); err == nil {
			t.Fatalf("invalid save accepted: %s", bad)
		}
		if _, err := WriteProgress(bad, p, p.Source, track); err == nil {
			t.Fatal("invalid save silently overwritten")
		}
	}
}

func TestMainMissionDailyAndBindingSourceRules(t *testing.T) {
	track, err := Parse(nativeTokens(t, "daily"))
	if err != nil {
		t.Fatal(err)
	}
	r, err := track.DailyRules()
	if err != nil {
		t.Fatal(err)
	}
	if r.FreeChanges != 1 || r.MaxBreakCount != 12 || r.BreakBonus != 3 || r.RandomGroupPoolCount != 1 || len(r.ChangeCosts) != 4 {
		t.Fatalf("native daily values: %+v", r)
	}
	if !r.LimitBonusDays["MON"] || r.LimitBonusDays["TUE"] || r.LimitBonusRewards[0].Count != 31 {
		t.Fatal("native bonus rules")
	}
	for _, limit := range []string{"20", "7"} {
		rules, err := ParseBinding("[content info]\n[name] `MainMission`\n[reset] `daily`\n[limit charac] " + limit + "\n[/content info]\x00")
		if err != nil || len(rules) != 1 {
			t.Fatalf("binding source: %v", err)
		}
		want := int32(20)
		if limit == "7" {
			want = 7
		}
		if rules[0].Limit != want {
			t.Fatal("hardcoded binding cap")
		}
	}
	if _, err := ParseBinding("[content info] [name] `MainMission` [reset] `daily` [limit charac] 0 [/content info]"); err == nil {
		t.Fatal("invalid binding limit")
	}
}
