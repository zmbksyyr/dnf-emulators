package catalog

import (
	"dfolan/internal/catalog/pvf"
	"os"
	"reflect"
	"strings"
	"testing"
)

func raidSourceTestTokens(values ...any) []pvf.Token {
	var ts []pvf.Token
	for _, value := range values {
		switch v := value.(type) {
		case int:
			ts = append(ts, pvf.Token{Type: 0, Value: int32(v)})
		case string:
			kind := byte(6)
			if strings.HasPrefix(v, "[") {
				kind = 3
			}
			ts = append(ts, pvf.Token{Type: kind, Text: v})
		}
	}
	return ts
}

func raidSourceTestReward() ScriptRecord {
	return ScriptRecord{Path: "reward.etc", SHA256: "fixture", Cells: raidSourceTestTokens(
		"[RAID]", 12, "[REPRESENTATIVE DUNGEON INDEX]", 42,
		"[PHASE]", "[CLEAR REWARD ITEM]", "[STATE REWARD]", "party_card", -1, 25, 100, 0, 0,
		"[/CLEAR REWARD ITEM]", "[/PHASE]",
		"[PHASE DIFFICULTY]", "single", "[CLEAR REWARD ITEM]", "[STATE REWARD]", "party_card", -1, 50, 200, 0, 0,
		"[/CLEAR REWARD ITEM]", "[/PHASE DIFFICULTY]", "[/RAID]")}
}

func TestRaidSourceRewardOwnershipAndModeIsolation(t *testing.T) {
	s := raidSourceTestReward()
	r, err := parseRaidSourceRewards(s, map[uint32]bool{42: true})
	if err != nil {
		t.Fatal(err)
	}
	if _, err := parseRaidSourceRewards(s, map[uint32]bool{43: true}); err == nil {
		t.Fatal("foreign dungeon bound")
	}
	p, err := r.Program("single")
	if err != nil || p.Rewards[0].Template != 200 {
		t.Fatal(p, err)
	}
	p.Rewards[0].Template = 333
	if r.Modes["single"].Rewards[0].Template != 200 {
		t.Fatal("source mutated")
	}
	if _, err := r.Program("hard"); err == nil {
		t.Fatal("absent mode fell back")
	}
	s.Cells[r.Modes["single"].Rewards[0].Row+4].Value = 777
	changed, err := parseRaidSourceRewards(s, map[uint32]bool{42: true})
	if err != nil || changed.Modes["single"].Rewards[0].Template != 777 || changed.Modes["normal"].Rewards[0].Template != 100 {
		t.Fatal(changed, err)
	}
	duplicate := s
	duplicate.Cells = append(append([]pvf.Token(nil), s.Cells...), s.Cells...)
	if _, err := parseRaidSourceRewards(duplicate, map[uint32]bool{42: true}); err == nil {
		t.Fatal("duplicate owner accepted")
	}
	for _, edit := range []func([]pvf.Token) []pvf.Token{
		func(ts []pvf.Token) []pvf.Token { return ts[:len(ts)-1] },
		func(ts []pvf.Token) []pvf.Token { ts[6].Type = 6; return ts },
		func(ts []pvf.Token) []pvf.Token { ts[9].Value = 0; return ts },
		func(ts []pvf.Token) []pvf.Token { ts[10].Value = -2; return ts },
	} {
		bad := s
		bad.Cells = edit(append([]pvf.Token(nil), s.Cells...))
		if _, err := parseRaidSourceRewards(bad, map[uint32]bool{42: true}); err == nil {
			t.Fatal("malformed reward accepted")
		}
	}
}

func TestRaidSourcePhasePreservesSignedLimitsAndEvents(t *testing.T) {
	s := ScriptRecord{Path: "single.etc", Cells: raidSourceTestTokens("[PHASE]", "[PHASE COIN LIMIT]", -1, "[MINIMAL DUNGEON CLEAR COUNT]", 2,
		"[DUNGEON INFO]", "[INDEX]", 42, "[TYPE]", "home", "[INIT STATE]", "open", "[/DUNGEON INFO]",
		"[TRIGGER]", "[IF]", "[SOURCE SYMBOL]", 1, "[/TRIGGER]", "[BEHAVIOR]", "[SET]", "[SOURCE SYMBOL]", 2, "[/BEHAVIOR]", "[/PHASE]")}
	p, err := parseRaidSourcePhases(s, "[PHASE]")
	if err != nil || len(p) != 1 || p[0].CoinLimit != -1 || p[0].MinimumClear != 2 || p[0].Dungeons[42].PartyMax != 0 || len(p[0].Events) != 1 {
		t.Fatal(p, err)
	}
	s.Cells[4].Value = 5
	p, err = parseRaidSourcePhases(s, "[PHASE]")
	if err != nil || p[0].MinimumClear != 5 {
		t.Fatal("qualification did not follow source", err)
	}
	s.Cells = s.Cells[:len(s.Cells)-1]
	if _, err := parseRaidSourcePhases(s, "[PHASE]"); err == nil {
		t.Fatal("unclosed phase accepted")
	}
}

func TestRaidSourceOptionalScalarDistinguishesAbsentFromZero(t *testing.T) {
	ts := raidSourceTestTokens("[START DELAY TIME]", 5, "[PHASE TIME OVER]", 0, "[HARD PHASE TIME OVER]")
	if v, ok, err := raidSourceOptionalScalar(ts, "[START DELAY TIME]"); err != nil || !ok || v != 5 {
		t.Fatal(v, ok, err)
	}
	// A declared zero is a declaration: the burst must not confuse it with a
	// field the source never carries.
	if v, ok, err := raidSourceOptionalScalar(ts, "[PHASE TIME OVER]"); err != nil || !ok || v != 0 {
		t.Fatal("declared zero treated as absent", v, ok, err)
	}
	if _, ok, err := raidSourceOptionalScalar(ts, "[WEEKLY CLEAR COUNT]"); err != nil || ok {
		t.Fatal("absent field reported as declared", ok, err)
	}
	if _, _, err := raidSourceOptionalScalar(ts, "[HARD PHASE TIME OVER]"); err == nil {
		t.Fatal("valueless declaration accepted")
	}
	duplicate := append(append([]pvf.Token(nil), ts...), raidSourceTestTokens("[START DELAY TIME]", 7)...)
	if _, _, err := raidSourceOptionalScalar(duplicate, "[START DELAY TIME]"); err == nil {
		t.Fatal("duplicate declaration accepted")
	}
	if _, _, err := raidSourceOptionalScalar(raidSourceTestTokens("[PHASE TIME OVER]", -1), "[PHASE TIME OVER]"); err == nil {
		t.Fatal("negative clock accepted")
	}
}

func TestFourRaidSourceRulesNativePVF(t *testing.T) {
	file := os.Getenv("DFO_PVF_CORE_TEST_ARCHIVE")
	if file == "" {
		t.Skip("native archive required")
	}
	a, err := OpenTestArchiveCached(file, os.Getenv("DFO_PVF_CORE_TEST_SHA256"))
	if err != nil {
		t.Fatal(err)
	}
	dir, err := ImportChannelDirectory(a)
	if err != nil {
		t.Fatal(err)
	}
	entries, err := ImportRaidEntrances(a, &dir)
	if err != nil {
		t.Fatal(err)
	}
	for _, channel := range []uint32{93, 98, 107, 111} {
		r := entries[channel].SourceRules
		if r == nil {
			t.Fatalf("channel %d: %s", channel, entries[channel].SourceRulesError)
		}
		if r.Header.SHA256 == "" || r.Symbols.SHA256 == "" || r.Rewards.Source.SHA256 == "" {
			t.Fatal("source identity missing")
		}
		for mode, phases := range r.Modes {
			if _, err := r.Rewards.Program(mode); err != nil {
				t.Fatal(err)
			}
			for _, p := range phases {
				t.Logf("channel=%d mode=%s source=%s phase=%d dungeons=%d events=%d coins=%d minimum=%d rewards=%d", channel, mode, p.Source.Path, p.Index, len(p.Dungeons), len(p.Events), p.CoinLimit, p.MinimumClear, len(r.Rewards.Modes[mode].Rewards))
			}
		}
	}
	nabel := entries[98].SourceRules
	if len(nabel.Modes) != 4 || nabel.Modes["single"][0].CoinLimit != -1 || nabel.Modes["match"][0].MinimumClear != 3 || nabel.Modes["normal"][0].MinimumClear != 2 {
		t.Fatal("Nabel mode boundaries lost")
	}
	if len(entries[111].SourceRules.Modes) != 1 {
		t.Fatal("Inae hard mode invented from timeout field")
	}
	// Compare the shared reward grammar against the existing Delezie pipeline
	// without replacing its ownership checks, save schema or live behavior.
	legacy := entries[112].Delezie.Rewards
	shared, err := parseRaidSourceRewards(nabel.Rewards.Source, map[uint32]bool{legacy.RepresentativeDungeon: true})
	if err != nil {
		t.Fatal(err)
	}
	for mode, want := range legacy.Modes {
		if !reflect.DeepEqual(shared.Modes[mode.Name()], want) {
			t.Fatalf("Delezie %s differs from established parser", mode.Name())
		}
	}
}
