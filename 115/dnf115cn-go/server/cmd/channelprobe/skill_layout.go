package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"fmt"
)

func entrySkillTrees(p catalog.Profession, state characters.InitialState, h catalog.Hotbar, saved characters.SkillLayout) ([2][]gamewire.Skill, error) {
	var trees [2][]gamewire.Skill
	// CreationPreset keeps every PVF growth-block grant whose tuple condition
	// (required level) is reached. Retain all source-granted actions/passives
	// in the actor state; the character file is the grant authority.
	learned := append([]catalog.Skill(nil), state.Skills...)
	bindings, e := h.Resolve(p, learned)
	if e != nil {
		return trees, e
	}
	// Retain the previous explicit-path profile for compatible saved setups.
	next := uint16(3)
	if h.SourceInitialOrder {
		next = uint16(len(bindings))
	}
	for _, id := range state.PresetSkillIDs {
		if _, ok := bindings[id]; !ok && !h.SourceInitialOrder && p.SkillIsActive(id) && next < h.InitialSlotLimit() {
			bindings[id] = next
			next++
		}
	}
	for t := range trees {
		treeLearned := append([]catalog.Skill(nil), learned...)
		for _, purchase := range state.Learned[t] {
			found := false
			for i := range treeLearned {
				if treeLearned[i].ID == purchase.ID {
					treeLearned[i].Level = purchase.Level
					found = true
					break
				}
			}
			if !found && purchase.Level > 0 {
				treeLearned = append(treeLearned, catalog.Skill{ID: purchase.ID, Level: purchase.Level})
			}
		}
		active := treeLearned[:0]
		for _, sk := range treeLearned {
			if sk.Level > 0 {
				active = append(active, sk)
			}
		}
		treeLearned = active
		used := map[uint16]bool{}
		assigned := map[uint16]uint16{}
		for _, sk := range treeLearned {
			if slot, ok := saved[t][sk.ID]; ok {
				if slot > 254 || used[slot] || isSkillShortcutSlot(slot) && !p.SkillIsActive(sk.ID) {
					return trees, fmt.Errorf("invalid restored skill slot")
				}
				used[slot] = true
				assigned[sk.ID] = slot
			}
		}
		palette := uint16(14)
		for _, sk := range treeLearned {
			slot, ok := assigned[sk.ID]
			if !ok {
				desired, bound := bindings[sk.ID]
				if bound && !used[desired] {
					slot = desired
				} else {
					for used[palette] && palette <= 254 {
						palette++
					}
					if palette > 254 {
						return trees, fmt.Errorf("skill palette full")
					}
					slot = palette
					palette++
				}
				used[slot] = true
			}
			trees[t] = append(trees[t], gamewire.Skill{ID: sk.ID, Level: sk.Level, Slot: slot})
		}
	}
	return trees, nil
}
func storedSkillLayout(trees [2][]gamewire.Skill) (out characters.SkillLayout) {
	for t, tree := range trees {
		out[t] = map[uint16]uint16{}
		for _, sk := range tree {
			out[t][sk.ID] = sk.Slot
		}
	}
	return
}

// 1463449ce..146344a1d sends tree8/from8/to8/-1i32; remaining
// bytes are cipher alignment, not extra gameplay fields.1456bce97/ced6/cee5
// reads the same three bytes on success, then14633f370 exchanges the slots.
func changeSkillSlots(p catalog.Profession, current [2][]gamewire.Skill, b []byte) ([2][]gamewire.Skill, []byte, error) {
	var next [2][]gamewire.Skill
	if len(b) != 16 || binary.LittleEndian.Uint32(b[3:]) != ^uint32(0) {
		return next, nil, fmt.Errorf("unsupported skill move envelope")
	}
	tree := int(b[0])
	if tree == 255 {
		tree = 0
	}
	if tree > 1 || b[1] == 255 || b[2] == 255 {
		return next, nil, fmt.Errorf("invalid skill move index")
	}
	from, to := uint16(b[1]), uint16(b[2])
	found := false
	for t, rows := range current {
		next[t] = append([]gamewire.Skill(nil), rows...)
	}
	for i, sk := range next[tree] {
		if sk.Slot == from {
			found = true
			if !p.SkillIsActive(sk.ID) {
				return next, nil, fmt.Errorf("passive skill cannot be dragged")
			}
			next[tree][i].Slot = to
		} else if sk.Slot == to {
			if isSkillShortcutSlot(from) && !p.SkillIsActive(sk.ID) {
				return next, nil, fmt.Errorf("passive cannot enter shortcut")
			}
			next[tree][i].Slot = from
		}
	}
	if !found {
		return next, nil, fmt.Errorf("source skill slot empty")
	}
	return next, []byte{1, b[0], b[1], b[2]}, nil
}

func isSkillShortcutSlot(slot uint16) bool {
	return slot < 6 || slot >= 198 && slot < 204
}

func skillShortcutSlots() []uint16 {
	return []uint16{0, 1, 2, 3, 4, 5, 198, 199, 200, 201, 202, 203}
}
