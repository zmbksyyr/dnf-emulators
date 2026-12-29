package catalog

import (
	"encoding/json"
	"fmt"
	"os"
	"sort"
	"strings"
)

type Hotbar struct {
	SourceInitialOrder  bool   `json:"source_initial_order,omitempty"`
	InitialVisibleSlots uint16 `json:"initial_visible_slots,omitempty"`
	Source              string `json:"source_sha256"`
	Job                 string `json:"job"`
	Advancement         byte   `json:"advancement"`
	Reference           string `json:"reference"`
	Slots               []struct {
		Key  string `json:"key"`
		Slot uint16 `json:"slot"`
		Path string `json:"skill_path"`
	} `json:"slots"`
}

func LoadHotbar(path, source string) (Hotbar, error) {
	var h Hotbar
	b, e := os.ReadFile(path)
	if e != nil {
		return h, e
	}
	if e = json.Unmarshal(b, &h); e != nil {
		return h, e
	}
	if h.Source != source || h.Reference == "" {
		return h, fmt.Errorf("hotbar reference/source mismatch")
	}
	return h, nil
}

// Resolve paths against this exact profession's PVF. A visual reference does
// not authorize granting a skill absent from the stored learned set.
func (h Hotbar) Resolve(p Profession, learned []Skill) (map[uint16]uint16, error) {
	out := map[uint16]uint16{}
	if !h.SourceInitialOrder && p.Job != h.Job || h.Advancement != 0 {
		return out, nil
	}
	if h.SourceInitialOrder {
		available := map[uint16]bool{}
		for _, sk := range learned {
			available[sk.ID] = sk.Level > 0
		}
		var candidates []uint16
		for _, sk := range learned {
			if !available[sk.ID] {
				continue
			}
			def, ok := p.SkillDefinitions[sk.ID]
			if !ok {
				return nil, fmt.Errorf("missing initial source skill %d", sk.ID)
			}
			if !p.SkillIsActive(sk.ID) || len(section(def.Cells, "[custom over icon]")) != 0 {
				continue
			}
			name := strings.ToLower(def.Path)
			if strings.HasSuffix(name, "/backstep.skl") {
				out[sk.ID] = 0
				continue
			}
			if strings.HasSuffix(name, "/quickstanding.skl") {
				out[sk.ID] = 2
				continue
			}
			candidates = append(candidates, sk.ID)
		}
		// PVF command token55 is Z. Prefer the source's basic Z attack, then
		// retain source grant order for the other initial profession action.
		baseSkill := map[uint16]bool{}
		for _, sk := range p.Skills {
			baseSkill[sk.ID] = true
		}
		sort.SliceStable(candidates, func(i, j int) bool {
			if baseSkill[candidates[i]] != baseSkill[candidates[j]] {
				return baseSkill[candidates[i]]
			}
			z := func(id uint16) bool {
				c := section(p.SkillDefinitions[id].Cells, "[command]")
				return len(c) == 1 && c[0].Type == 5 && c[0].Value == 55
			}
			return z(candidates[i]) && !z(candidates[j])
		})
		for i, id := range candidates {
			if i >= 2 {
				break
			}
			out[id] = uint16(1 + 2*i)
		}
		return out, nil
	}
	occupied := map[uint16]bool{}
	for _, binding := range h.Slots {
		if binding.Slot >= 14 || occupied[binding.Slot] {
			return nil, fmt.Errorf("invalid hotbar position")
		}
		found := false
		for _, skill := range learned {
			def, ok := p.SkillDefinitions[skill.ID]
			if !ok || !strings.EqualFold(def.Path, binding.Path) {
				continue
			}
			kind := section(def.Cells, "[type]")
			if skill.Level == 0 || len(kind) != 1 || kind[0].Text != "[active]" {
				return nil, fmt.Errorf("hotbar points to unavailable active skill")
			}
			out[skill.ID] = binding.Slot
			occupied[binding.Slot] = true
			found = true
			break
		}
		if !found {
			return nil, fmt.Errorf("hotbar skill %s is not learned by this character", binding.Path)
		}
	}
	return out, nil
}

func (h Hotbar) InitialSlotLimit() uint16 {
	if h.SourceInitialOrder && h.InitialVisibleSlots > 0 && h.InitialVisibleSlots <= 14 {
		return h.InitialVisibleSlots
	}
	return 14
}
