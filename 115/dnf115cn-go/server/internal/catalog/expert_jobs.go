package catalog

import (
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"os"
	"sort"
)

// IDs and definitions come from the current list/expertjob.lst, not a region
// reference. Keep full scripts for future production/recipe owners.
type ExpertJobs struct {
	Source pvf.ArchiveSnapshot
	Index  Script
	Jobs   map[byte]Script
}
type ExpertInitial struct {
	Type             byte
	Experience       uint32
	Level, Endurance uint32
	Recipes          []uint32
	Qualifications   []byte
	Skills           []Skill
}

func (c ExpertJobs) Initial(kind byte) (ExpertInitial, error) {
	out := ExpertInitial{Type: kind}
	s, ok := c.Jobs[kind]
	if !ok {
		return out, fmt.Errorf("expert profession not sourced")
	}
	exp := section(s.Cells, "[expertness exp]")
	if len(exp) == 0 || len(exp)%3 != 0 {
		return out, fmt.Errorf("expert %d experience table width %d in %s", kind, len(exp), s.Path)
	}
	// Native147f27c03/c2d/c4c: threshold, flag, localized title. ReadText
	// omits unresolved localized titles, so numeric-only output is NOT pairs.
	for i := 0; i < len(exp); i += 3 {
		if exp[i].Type != 0 || exp[i].Value <= 0 || exp[i+1].Type != 0 || exp[i+1].Value != 0 || (exp[i+2].Type != 8 && exp[i+2].Type != 6) {
			return out, fmt.Errorf("unsupported expert experience row")
		}
		if i > 0 && exp[i].Value <= exp[i-3].Value {
			return out, fmt.Errorf("unordered expert levels")
		}
	}
	out.Level = 1 // Level before the first positive experience threshold.
	grants := section(s.Cells, "[skill]")
	if len(grants)%2 != 0 {
		return out, fmt.Errorf("invalid expert skill pairs")
	}
	for i := 0; i < len(grants); i += 2 {
		if grants[i].Type != 0 || grants[i].Value < 1 || grants[i].Value > 65535 || grants[i+1].Type != 0 || grants[i+1].Value < 1 || grants[i+1].Value > 255 {
			return out, fmt.Errorf("invalid expert skill")
		}
		out.Skills = append(out.Skills, Skill{ID: uint16(grants[i].Value), Level: byte(grants[i+1].Value)})
	}
	endurance := section(s.Cells, "[endurance initial value]")
	if kind == 1 || kind == 3 {
		if len(endurance) != 1 || endurance[0].Type != 0 || endurance[0].Value <= 0 {
			return out, fmt.Errorf("expert machine initial endurance missing")
		}
		out.Endurance = uint32(endurance[0].Value)
	}
	recipes := section(s.Cells, "[auto learn recipe]")
	if len(recipes)%2 != 0 {
		return out, fmt.Errorf("invalid expert auto recipes")
	}
	for i := 0; i < len(recipes); i += 2 {
		if recipes[i].Type != 0 || recipes[i].Value <= 0 || recipes[i+1].Type != 0 || recipes[i+1].Value <= 0 {
			return out, fmt.Errorf("invalid expert auto recipe")
		}
		if uint32(recipes[i].Value) <= out.Level {
			out.Recipes = append(out.Recipes, uint32(recipes[i+1].Value))
		}
	}
	if kind == 1 {
		// Explicit nested [rarity recipe]/[rarity] groups, with their own
		// [expert job level]. Never use the outer group count as the rarity.
		inside := false
		rarity, required := int32(-1), int32(-1)
		seen := map[byte]bool{}
		for i, t := range s.Cells {
			if t.Text == "[rarity recipe]" {
				inside = true
			}
			if t.Text == "[/rarity recipe]" {
				inside = false
			}
			if !inside {
				continue
			}
			if t.Text == "[rarity]" || t.Text == "[expert job level]" {
				if i+1 >= len(s.Cells) || s.Cells[i+1].Type != 0 {
					return out, fmt.Errorf("invalid qualification rule")
				}
				if t.Text == "[rarity]" {
					rarity = s.Cells[i+1].Value
					required = -1
				} else {
					required = s.Cells[i+1].Value
				}
			}
			if t.Text == "[/rarity]" {
				if rarity < 0 || rarity > 255 || required < 1 || seen[byte(rarity)] {
					return out, fmt.Errorf("invalid qualification group")
				}
				seen[byte(rarity)] = true
				if uint32(required) <= out.Level {
					out.Qualifications = append(out.Qualifications, byte(rarity))
				}
			}
		}
		sort.Slice(out.Qualifications, func(i, j int) bool { return out.Qualifications[i] < out.Qualifications[j] })
	}
	return out, nil
}
func LoadExpertJobs(path, hash string) (ExpertJobs, error) {
	var c ExpertJobs
	b, e := os.ReadFile(path)
	if e != nil {
		return c, e
	}
	if e = json.Unmarshal(b, &c); e != nil {
		return c, e
	}
	if c.Source.Checksum != hash || len(c.Jobs) == 0 {
		return c, fmt.Errorf("expert catalog source mismatch")
	}
	for k := range c.Jobs {
		if _, e = c.Initial(k); e != nil {
			return c, e
		}
	}
	return c, nil
}
