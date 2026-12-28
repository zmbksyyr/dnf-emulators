package catalog

import (
	"dfolan/internal/catalog/pvf"
	"fmt"
)

// The row types share the already validated native STATE REWARD reader
// contract with Delezie. Grade/Extra are not quantities; Template may be -1.
type RaidSourceRewards struct {
	Source                      ScriptRecord
	Kind, RepresentativeDungeon uint32
	Modes                       map[string]DelezieModeRewards
}

func parseRaidSourceRewards(source ScriptRecord, owned map[uint32]bool) (*RaidSourceRewards, error) {
	blocks, err := raidSourceBlocks(source.Cells, "[RAID]")
	if err != nil {
		return nil, err
	}
	var result *RaidSourceRewards
	for _, block := range blocks {
		ts := source.Cells[block.Start:block.End]
		dungeon, e := raidSourceScalar(ts, "[REPRESENTATIVE DUNGEON INDEX]")
		if e != nil {
			return nil, e
		}
		if dungeon <= 0 || !owned[uint32(dungeon)] {
			continue
		}
		if result != nil {
			return nil, fmt.Errorf("ambiguous raid reward ownership")
		}
		if len(ts) == 0 || ts[0].Type != 0 || ts[0].Value <= 0 {
			return nil, fmt.Errorf("invalid raid reward identity")
		}
		r := &RaidSourceRewards{Source: source, Kind: uint32(ts[0].Value), RepresentativeDungeon: uint32(dungeon), Modes: map[string]DelezieModeRewards{}}
		for i := 1; i < len(ts); {
			if ts[i].Type != 3 {
				return nil, fmt.Errorf("invalid raid reward field at %d", i)
			}
			if ts[i].Text == "[REPRESENTATIVE DUNGEON INDEX]" {
				i += 2
				continue
			}
			tag, mode := ts[i].Text, ""
			switch tag {
			case "[PHASE]":
				mode = "normal"
			case "[RAID PHASE OF HARDMODE]":
				mode = "hard"
			case "[PHASE DIFFICULTY]":
				if i+1 >= len(ts) || ts[i+1].Type != 6 {
					return nil, fmt.Errorf("missing reward mode")
				}
				mode = ts[i+1].Text
				if mode != "normal" && mode != "hard" && mode != "single" && mode != "match" {
					return nil, fmt.Errorf("unsupported reward mode %q", mode)
				}
			default:
				return nil, fmt.Errorf("unsupported raid reward field %s", tag)
			}
			if _, exists := r.Modes[mode]; exists {
				return nil, fmt.Errorf("duplicate reward mode %s", mode)
			}
			end := i + 1
			for end < len(ts) && !(ts[end].Type == 3 && ts[end].Text == "[/"+tag[1:]) {
				end++
			}
			if end == len(ts) {
				return nil, fmt.Errorf("unclosed reward mode %s", mode)
			}
			start := i + 1
			if tag == "[PHASE DIFFICULTY]" {
				start++
			}
			m, e := parseRaidSourceRewardMode(ts[start:end], block.Start+start)
			if e != nil {
				return nil, fmt.Errorf("%s %s: %w", source.Path, mode, e)
			}
			r.Modes[mode] = m
			i = end + 1
		}
		if len(r.Modes) == 0 {
			return nil, fmt.Errorf("empty raid reward modes")
		}
		result = r
	}
	if result == nil {
		return nil, fmt.Errorf("no raid reward representative belongs to source phase")
	}
	return result, nil
}

func parseRaidSourceRewardMode(ts []pvf.Token, offset int) (DelezieModeRewards, error) {
	var m DelezieModeRewards
	clear, seenClear, seenCommon := false, false, false
	for i := 0; i < len(ts); i++ {
		if ts[i].Type != 3 {
			return m, fmt.Errorf("unowned reward value at %d", offset+i)
		}
		switch ts[i].Text {
		case "[CLEAR REWARD ITEM]":
			if clear || seenClear || seenCommon {
				return m, fmt.Errorf("duplicate/misordered clear rewards")
			}
			clear, seenClear = true, true
		case "[/CLEAR REWARD ITEM]":
			if !clear || len(m.Rewards) == 0 {
				return m, fmt.Errorf("empty/orphan clear rewards")
			}
			clear = false
		case "[STATE REWARD]":
			if !clear || i+6 >= len(ts) || ts[i+1].Type != 6 || ts[i+1].Text == "" {
				return m, fmt.Errorf("invalid state reward")
			}
			v, err := delezieRewardInts(ts, i+2, 5)
			if err != nil {
				return m, err
			}
			if v[0] < -1 || v[0] > 4 || !validDelezieReward(v[1], v[2], v[3]) {
				return m, fmt.Errorf("invalid state reward values")
			}
			m.Rewards = append(m.Rewards, DelezieRewardRow{Row: offset + i, Kind: ts[i+1].Text, Group: v[0], Weight: uint32(v[1]), Template: v[2], Grade: v[3], Extra: v[4]})
			i += 6
		case "[SPECIAL COMMON REWARD]":
			if clear || !seenClear || seenCommon {
				return m, fmt.Errorf("invalid common reward position")
			}
			seenCommon = true
			for i++; i < len(ts) && !(ts[i].Type == 3 && ts[i].Text == "[/SPECIAL COMMON REWARD]"); i += 4 {
				if ts[i].Type != 6 || ts[i].Text == "" {
					return m, fmt.Errorf("invalid common reward kind")
				}
				v, err := delezieRewardInts(ts, i+1, 3)
				if err != nil {
					return m, err
				}
				if !validDelezieReward(v[0], v[1], v[2]) {
					return m, fmt.Errorf("invalid common reward values")
				}
				m.Common = append(m.Common, DelezieCommonRewardRow{Row: offset + i, Kind: ts[i].Text, Weight: uint32(v[0]), Template: v[1], Grade: v[2]})
			}
			if i == len(ts) || len(m.Common) == 0 {
				return m, fmt.Errorf("unclosed/empty common reward")
			}
		default:
			return m, fmt.Errorf("unsupported reward field %s", ts[i].Text)
		}
	}
	if clear || !seenClear {
		return m, fmt.Errorf("incomplete clear rewards")
	}
	return m, nil
}

// Program returns an isolated selected mode. Missing modes never fall back to
// normal, and callers cannot mutate a different party's catalog through it.
func (r *RaidSourceRewards) Program(mode string) (DelezieModeRewards, error) {
	if r == nil {
		return DelezieModeRewards{}, fmt.Errorf("raid reward source missing")
	}
	m, exists := r.Modes[mode]
	if !exists {
		return DelezieModeRewards{}, fmt.Errorf("raid reward mode %q missing", mode)
	}
	m.Rewards = append([]DelezieRewardRow(nil), m.Rewards...)
	m.Common = append([]DelezieCommonRewardRow(nil), m.Common...)
	return m, nil
}
