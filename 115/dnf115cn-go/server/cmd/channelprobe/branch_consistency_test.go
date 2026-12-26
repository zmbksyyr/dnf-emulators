package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"fmt"
	"testing"
)

func TestEveryPVFCreationBranchKeepsGrowthSkillsAndEquipmentAligned(t *testing.T) {
	const source = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	c, err := catalog.LoadStarter("../../../data/catalog/starter.json", source)
	if err != nil {
		t.Fatal(err)
	}
	g, err := catalog.LoadGameplay("../../../data/catalog/gameplay.json", source)
	if err != nil {
		t.Fatal(err)
	}
	h, err := catalog.LoadHotbar("../../configs/initial-hotbar.json", source)
	if err != nil {
		t.Fatal(err)
	}
	for _, p := range c.Professions {
		for _, branch := range p.Branches {
			name := fmt.Sprintf("P%dB%d", p.ID, branch.Index)
			state := characters.InitialState{Source: source, Profession: p.ID, BirthStage: "pending", Attributes: p.Attributes, Skills: append([]catalog.Skill(nil), p.Skills...)}
			seen := map[uint16]bool{}
			for _, skill := range state.Skills {
				seen[skill.ID] = true
			}
			for _, skill := range branch.Skills {
				if skill.Condition <= 1 && !seen[skill.ID] {
					state.Skills = append(state.Skills, skill)
					seen[skill.ID] = true
				}
			}
			role := characters.Role{ID: 1, Name: name, Profession: p.ID, Growth: branch.Index, Level: 1, CreatedAt: "2026-09-12T00:00:00Z"}
			plan, err := prepareEntry(role, state, c, h)
			if err != nil {
				t.Fatalf("profession=%d branch=%d: %v", p.ID, branch.Index, err)
			}
			var trees [2][]gamewire.Skill
			for _, packet := range plan {
				if packet.Name == "actor_basic" {
					// 56.5 moved actorID to @183; the new 178-byte blob is
					// still an unmapped zero placeholder, so there is no
					// profession/growth offset here to assert yet.
					if !gamewire.IsEntry565ActorBasic(packet.Body) || binary.LittleEndian.Uint16(packet.Body[183:]) != 1 {
						t.Fatalf("profession=%d branch=%d actor565 identity mismatch", p.ID, branch.Index)
					}
				}
			}
			trees, err = entrySkillTrees(p, state, h, characters.SkillLayout{})
			if err != nil {
				t.Fatal(err)
			}
			for tree := range trees {
				got := map[uint16]bool{}
				visible := 0
				for _, skill := range trees[tree] {
					got[skill.ID] = true
					if skill.Slot < 14 {
						visible++
						if !p.SkillIsActive(skill.ID) {
							t.Fatalf("profession=%d branch=%d passive visible", p.ID, branch.Index)
						}
					}
				}
				for id := range seen {
					if !got[id] {
						t.Fatalf("profession=%d branch=%d missing skill=%d", p.ID, branch.Index, id)
					}
				}
				if branch.Index > 0 && visible != 4 {
					t.Fatalf("profession=%d branch=%d visible=%d want=4", p.ID, branch.Index, visible)
				}
			}
			for category, id := range branch.Equipment {
				if id == 0 {
					continue
				}
				item, ok := g.Items[id]
				if !ok || item.Kind != category || item.MinimumLevel > 1 {
					t.Fatalf("profession=%d branch=%d equipment=%s/%d mismatch", p.ID, branch.Index, category, id)
				}
			}
		}
	}
}
