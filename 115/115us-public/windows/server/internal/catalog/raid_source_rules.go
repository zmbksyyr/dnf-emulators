package catalog

import (
	"dfolan/internal/catalog/pvf"
	"fmt"
	"strings"
)

// RaidSourceRules retains mode-specific ETC programs. Loading a program does
// not authorize a channel/mode or implement its client action bindings.
type RaidSourceRules struct {
	Header, Symbols             ScriptRecord
	WeeklyClears, WeeklyRewards uint32
	// The raid clock and the preparing delay are top-level declarations, not
	// [SET TIMER] events: 93 雾神 900/600, 98+107 人造神纳波尔 9999, 111 雾岚
	// 1800. A zero means the source declares nothing for that field.
	StartDelaySeconds, TimeoutSeconds, HardTimeoutSeconds uint32
	// HardTimeoutDeclared separates "the source declares no hard clock" from
	// "the hard clock is zero". 人造神纳波尔 declares one [PHASE TIME OVER]
	// (9999) and no [HARD PHASE TIME OVER] at all, so its hard mode runs on the
	// same clock the source did declare; treating the absent row as zero would
	// publish no countdown at all.
	HardTimeoutDeclared bool
	Modes               map[string][]RaidSourcePhase
	Rewards             *RaidSourceRewards
}

type RaidSourcePhase struct {
	Source ScriptRecord
	Tag    string
	Index  int
	// Signed: native single/match scripts use -1. Never cast it to uint32.
	CoinLimit    int32
	MinimumClear uint32
	Dungeons     map[uint32]AsrahanDungeon
	Events       []AsrahanSourceEvent
}

type raidSourceBlock struct{ Start, End int }

// Only structurally paired tags are scanned here. Symbol operands are also
// Type 3, so treating every bracketed token as a nested section is incorrect.
func raidSourceBlocks(ts []pvf.Token, tag string) ([]raidSourceBlock, error) {
	var out []raidSourceBlock
	start := -1
	close := "[/" + tag[1:]
	for i, t := range ts {
		if t.Type != 3 {
			continue
		}
		if t.Text == tag {
			if start >= 0 {
				return nil, fmt.Errorf("nested %s at %d", tag, i)
			}
			start = i + 1
		} else if t.Text == close {
			if start < 0 {
				return nil, fmt.Errorf("orphan %s at %d", close, i)
			}
			out = append(out, raidSourceBlock{start, i})
			start = -1
		}
	}
	if start >= 0 {
		return nil, fmt.Errorf("unclosed %s", tag)
	}
	return out, nil
}

func raidSourceScalar(ts []pvf.Token, tag string) (int32, error) {
	found := false
	var value int32
	for i, t := range ts {
		if t.Type != 3 || t.Text != tag {
			continue
		}
		if found || i+1 >= len(ts) || ts[i+1].Type != 0 || (i+2 < len(ts) && ts[i+2].Type != 3) {
			return 0, fmt.Errorf("invalid/duplicate %s", tag)
		}
		found, value = true, ts[i+1].Value
	}
	if !found {
		return 0, fmt.Errorf("missing %s", tag)
	}
	return value, nil
}

// raidSourceOptionalScalar reads a leaf that a source may omit. Absence is
// reported separately from a zero value so a caller never publishes a number
// the source never declared.
func raidSourceOptionalScalar(ts []pvf.Token, tag string) (uint32, bool, error) {
	var value uint32
	found := false
	for i, t := range ts {
		if t.Type != 3 || t.Text != tag {
			continue
		}
		if found || i+1 >= len(ts) || ts[i+1].Type != 0 || ts[i+1].Value < 0 {
			return 0, false, fmt.Errorf("invalid/duplicate %s", tag)
		}
		found, value = true, uint32(ts[i+1].Value)
	}
	return value, found, nil
}

func parseRaidSourcePhases(source ScriptRecord, tag string) ([]RaidSourcePhase, error) {
	blocks, err := raidSourceBlocks(source.Cells, tag)
	if err != nil {
		return nil, err
	}
	var out []RaidSourcePhase
	for index, block := range blocks {
		ts := source.Cells[block.Start:block.End]
		p := RaidSourcePhase{Source: source, Tag: tag, Index: index, Dungeons: map[uint32]AsrahanDungeon{}}
		p.CoinLimit, err = raidSourceScalar(ts, "[PHASE COIN LIMIT]")
		if err != nil || p.CoinLimit < -1 {
			return nil, fmt.Errorf("%s: invalid coin limit: %v", source.Path, err)
		}
		minimum, e := raidSourceScalar(ts, "[MINIMAL DUNGEON CLEAR COUNT]")
		if e != nil || minimum < 0 {
			return nil, fmt.Errorf("%s: invalid clear qualification: %v", source.Path, e)
		}
		p.MinimumClear = uint32(minimum)
		dungeons, e := raidSourceBlocks(ts, "[DUNGEON INFO]")
		if e != nil {
			return nil, e
		}
		for _, dungeon := range dungeons {
			cells := ts[dungeon.Start:dungeon.End]
			id, e := raidSourceScalar(cells, "[INDEX]")
			if e != nil || id <= 0 {
				return nil, fmt.Errorf("invalid raid dungeon identity")
			}
			if _, exists := p.Dungeons[uint32(id)]; exists {
				return nil, fmt.Errorf("duplicate raid dungeon %d", id)
			}
			d := AsrahanDungeon{Fields: map[string][]pvf.Token{}}
			for i := 0; i < len(cells); {
				if cells[i].Type != 3 {
					return nil, fmt.Errorf("invalid dungeon field")
				}
				name := cells[i].Text
				j := i + 1
				for j < len(cells) && cells[j].Type != 3 {
					j++
				}
				if _, exists := d.Fields[name]; exists {
					return nil, fmt.Errorf("duplicate dungeon field %s", name)
				}
				d.Fields[name] = append([]pvf.Token(nil), cells[i+1:j]...)
				i = j
			}
			state := d.Fields["[INIT STATE]"]
			if len(state) != 1 || state[0].Type != 6 || state[0].Text == "" {
				return nil, fmt.Errorf("missing dungeon initial state")
			}
			d.InitialState = state[0].Text
			if kind := d.Fields["[TYPE]"]; len(kind) > 0 {
				if len(kind) != 1 || kind[0].Type != 6 {
					return nil, fmt.Errorf("invalid dungeon type")
				}
				d.Kind = kind[0].Text
			}
			// Home/neutral nodes may omit this field. Absence is preserved.
			if limit, exists := d.Fields["[PARTY MAX]"]; exists {
				if len(limit) != 1 || limit[0].Type != 0 || limit[0].Value <= 0 {
					return nil, fmt.Errorf("invalid dungeon party limit")
				}
				d.PartyMax = uint32(limit[0].Value)
			}
			p.Dungeons[uint32(id)] = d
		}
		triggers, e := raidSourceBlocks(ts, "[TRIGGER]")
		if e != nil {
			return nil, e
		}
		behaviors, e := raidSourceBlocks(ts, "[BEHAVIOR]")
		if e != nil || len(triggers) != len(behaviors) {
			return nil, fmt.Errorf("unpaired raid events")
		}
		for i, trigger := range triggers {
			behavior := behaviors[i]
			if trigger.End+2 != behavior.Start || trigger.Start == trigger.End || behavior.Start == behavior.End {
				return nil, fmt.Errorf("invalid raid event ordering")
			}
			p.Events = append(p.Events, AsrahanSourceEvent{Trigger: append([]pvf.Token(nil), ts[trigger.Start:trigger.End]...), Behavior: append([]pvf.Token(nil), ts[behavior.Start:behavior.End]...)})
		}
		if len(p.Dungeons) == 0 || len(p.Events) == 0 {
			return nil, fmt.Errorf("incomplete raid phase %s", source.Path)
		}
		out = append(out, p)
	}
	return out, nil
}

func importRaidSourceRules(a *pvf.Archive, name string, rewards ScriptRecord) (*RaidSourceRules, error) {
	source, err := ResolveScript(a, name)
	if err != nil {
		return nil, err
	}
	normal, err := parseRaidSourcePhases(source, "[PHASE]")
	if err != nil || len(normal) == 0 {
		return nil, fmt.Errorf("%s: normal phase missing: %v", name, err)
	}
	r := &RaidSourceRules{Header: source, Modes: map[string][]RaidSourcePhase{"normal": normal}}
	owned := map[uint32]bool{}
	for _, p := range normal {
		for id := range p.Dungeons {
			owned[id] = true
		}
	}
	r.Rewards, err = parseRaidSourceRewards(rewards, owned)
	if err != nil {
		return nil, err
	}
	r.Symbols, err = ResolveScript(a, name+".symbol")
	if err != nil {
		return nil, err
	}
	for _, field := range []struct {
		tag    string
		target *uint32
	}{{"[WEEKLY CLEAR COUNT]", &r.WeeklyClears}, {"[WEEKLY REWARD COUNT]", &r.WeeklyRewards}} {
		v, e := raidSourceScalar(source.Cells, field.tag)
		if e != nil || v < 0 {
			return nil, fmt.Errorf("%s: invalid %s: %v", name, field.tag, e)
		}
		*field.target = uint32(v)
	}
	for _, field := range []struct {
		tag    string
		target *uint32
	}{{"[START DELAY TIME]", &r.StartDelaySeconds}, {"[PHASE TIME OVER]", &r.TimeoutSeconds}, {"[HARD PHASE TIME OVER]", &r.HardTimeoutSeconds}} {
		v, ok, e := raidSourceOptionalScalar(source.Cells, field.tag)
		if e != nil {
			return nil, fmt.Errorf("%s: %s: %v", name, field.tag, e)
		}
		if ok {
			*field.target = v
		}
		if field.tag == "[HARD PHASE TIME OVER]" {
			r.HardTimeoutDeclared = ok
		}
	}
	for mode := range r.Rewards.Modes {
		if mode == "normal" {
			continue
		}
		// These are source candidates, not an inferred channel authorization.
		// An embedded hard tree and an external tree must never be merged.
		var phases []RaidSourcePhase
		if mode == "hard" {
			phases, err = parseRaidSourcePhases(source, "[RAID PHASE OF HARDMODE]")
			if err != nil {
				return nil, err
			}
		}
		variant := strings.TrimSuffix(name, ".etc") + "_" + mode + ".etc"
		if _, exists := a.FindFile(variant); exists {
			if len(phases) > 0 {
				return nil, fmt.Errorf("ambiguous raid mode %s", mode)
			}
			s, e := ResolveScript(a, variant)
			if e != nil {
				return nil, e
			}
			phases, err = parseRaidSourcePhases(s, "[PHASE]")
			if err != nil {
				return nil, err
			}
		}
		if len(phases) == 0 {
			return nil, fmt.Errorf("reward mode %s has no independent phase source", mode)
		}
		r.Modes[mode] = phases
	}
	return r, nil
}
