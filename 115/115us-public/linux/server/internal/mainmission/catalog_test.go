package mainmission

import (
	"dfolan/internal/catalog/pvf"
	"encoding/json"
	"os"
	"testing"
)

func nativeTokens(t *testing.T, name string) []pvf.Token {
	t.Helper()
	b, err := os.ReadFile("testdata/" + name + ".tokens.json")
	if err != nil {
		t.Fatal(err)
	}
	var tokens []pvf.Token
	if err = json.Unmarshal(b, &tokens); err != nil {
		t.Fatal(err)
	}
	return tokens
}

func TestMainMissionNativeSource(t *testing.T) {
	d, err := Parse(nativeTokens(t, "daily"))
	if err != nil {
		t.Fatal(err)
	}
	w, err := Parse(nativeTokens(t, "weekly"))
	if err != nil {
		t.Fatal(err)
	}
	if len(d.Missions) != 14 || len(w.Missions) != 14 || d.MaxPoints != 150 || w.MaxPoints != 200 {
		t.Fatal("native mission/point tables changed")
	}
	if d.Positions["Limit"] != 3 || d.RandomTypes["Limit"] != "GroupRandom" {
		t.Fatal("daily grouping not parsed")
	}
	// Weekly has no daily category-position table. Inventing one would make
	// the apparently similar two halves of the UI use different rules.
	if len(w.Positions) != 0 {
		t.Fatal("weekly inherited daily slots")
	}
	m, err := d.Resolve(4001, Facts{Level: 100})
	if err != nil {
		t.Fatal(err)
	}
	if m.ID != 4000 || len(m.Conditions) != 2 || m.Conditions[0].Kind != "clear quest" || m.Conditions[1].Target != 16 {
		t.Fatal("native replacement/AND conditions lost")
	}
	m, err = d.Resolve(4001, Facts{Level: 115})
	if err != nil || m.ID != 4001 {
		t.Fatalf("eligible primary: %+v, %v", m, err)
	}
	m, err = w.Resolve(20, Facts{Level: 115})
	if err != nil || m.ID != 21 {
		t.Fatalf("account fame replacement: %+v, %v", m, err)
	}
	if _, err = w.Resolve(20, Facts{Level: 99, AccountMaximumFame: 20000}); err == nil {
		t.Fatal("level gate bypassed")
	}
	if len(d.PointRewards) != 1 || d.PointRewards[0].Groups[0].Items[0] != (Reward{10362429, 14}) {
		t.Fatal("daily accumulated rewards")
	}
	if w.PointRewards[0].ID != 1 || w.PointRewards[0].Groups[0].Points != 200 {
		t.Fatal("weekly accumulated rewards")
	}
}

func TestMainMissionSourceChangesDriveExecution(t *testing.T) {
	tokens := nativeTokens(t, "daily")
	var changed int
	for i := range tokens {
		if tokens[i].Type == 3 && tokens[i].Text == "[joinable charac level]" {
			tokens[i+1].Value = 101
			changed++
		}
		if tokens[i].Type == 3 && tokens[i].Text == "[clear condition]" && tokens[i+1].Text == "use skill" {
			tokens[i+2].Value = 19
			changed++
		}
		if tokens[i].Type == 0 && tokens[i].Value == 10362432 {
			tokens[i+1].Value = 27
			changed++
		}
	}
	if changed < 3 {
		t.Fatal("fixture mutations not applied")
	}
	d, err := Parse(tokens)
	if err != nil {
		t.Fatal(err)
	}
	if _, err = d.Resolve(400, Facts{Level: 100}); err == nil {
		t.Fatal("source level change ignored")
	}
	m, err := d.Resolve(400, Facts{Level: 101})
	if err != nil {
		t.Fatal(err)
	}
	if m.Conditions[0].Target != 19 || m.Rewards[0].Count != 27 {
		t.Fatal("source target/reward changes ignored")
	}
	s := Slot{MissionID: m.ID}
	s, err = s.Advance(m, 0, 15)
	if err != nil {
		t.Fatal(err)
	}
	if s.Complete(m) {
		t.Fatal("old hardcoded target completed mission")
	}
	s, err = s.Advance(m, 0, 2147483647)
	if err != nil {
		t.Fatal(err)
	}
	if s.Counters[0] != 19 {
		t.Fatal("native equality requires saturating progress")
	}
	s, rewards, points, err := s.Claim(m)
	if err != nil || rewards[0].Count != 27 || points != m.Points {
		t.Fatalf("source claim: %v", err)
	}
	_, rewards, points, err = s.Claim(m)
	if err != nil || len(rewards) != 0 || points != 0 {
		t.Fatal("duplicate reward intent")
	}
}

func TestMainMissionRejectsMalformedSource(t *testing.T) {
	for _, mutation := range []string{"float", "missing-end", "missing-index", "duplicate-index", "bad-replacement", "negative-reward"} {
		t.Run(mutation, func(t *testing.T) {
			tokens := nativeTokens(t, "daily")
			switch mutation {
			case "float":
				for i := range tokens {
					if tokens[i].Text == "[joinable charac level]" {
						tokens[i+1].Type = 2
						break
					}
				}
			case "missing-end":
				tokens = tokens[:len(tokens)-1]
			case "missing-index":
				for i := range tokens {
					if tokens[i].Text == "[index]" {
						tokens[i].Text = "[missing index]"
						break
					}
				}
			case "duplicate-index":
				for i := range tokens {
					if tokens[i].Text == "[index]" && tokens[i+1].Value == 300 {
						tokens[i+1].Value = 175
						break
					}
				}
			case "bad-replacement":
				for i := range tokens {
					if tokens[i].Text == "[type]" && tokens[i+2].Value == 4000 {
						tokens[i+2].Value = 999999
						break
					}
				}
			case "negative-reward":
				for i := range tokens {
					if tokens[i].Type == 0 && tokens[i].Value == 10362432 {
						tokens[i+1].Value = -1
						break
					}
				}
			}
			if _, err := Parse(tokens); err == nil {
				t.Fatal("malformed native source accepted")
			}
		})
	}
}

func TestMainMissionProgressRequiresEveryCondition(t *testing.T) {
	d, err := Parse(nativeTokens(t, "daily"))
	if err != nil {
		t.Fatal(err)
	}
	m, _ := d.Mission(4000)
	s := Slot{MissionID: m.ID}
	s, err = s.Advance(m, 0, m.Conditions[0].Target)
	if err != nil {
		t.Fatal(err)
	}
	if _, _, _, err = s.Claim(m); err == nil {
		t.Fatal("partial mission granted reward")
	}
	s, err = s.Advance(m, 1, m.Conditions[1].Target)
	if err != nil || !s.Complete(m) {
		t.Fatal("both conditions did not complete")
	}
	if _, err = s.Advance(m, 8, 1); err == nil {
		t.Fatal("invalid counter accepted")
	}
	if _, err = s.Advance(m, 0, -1); err == nil {
		t.Fatal("negative event accepted")
	}
	s.Counters[0]++
	if _, _, _, err = s.Claim(m); err == nil {
		t.Fatal("corrupt counter accepted")
	}
}

func TestMainMissionUnknownAppearanceFailsClosed(t *testing.T) {
	_, err := Eligible([]Field{{Name: "future condition"}}, Facts{Level: 115})
	if err == nil {
		t.Fatal("unknown predicate silently broadened eligibility")
	}
}
