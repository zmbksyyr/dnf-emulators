package catalog

import "fmt"

// CreationPreset preserves the separate option sent by the current create
// dialog (141a34ac6, UI field+14c). It is not the actor's advancement byte.
// The matching PVF growth block supplies its initial grants, whose tuple
// condition is the source grant's required level.
//
// Like the V5 PvfSkillCatalog.FreeSkills reference, publish every grant in
// the character's actual growth block whose required level is reached. Do
// not infer extra active/passive exclusions from attack counts or the base
// skill list: the character file itself is the grant authority. For example
// Swordman growth 1 at level 1 has 8 base grants plus 11 growtype-2 grants.
func (p Profession) CreationPreset(options []byte, level byte) (InitialBranch, error) {
	index := byte(0)
	if len(options) >= 10 && options[4] == 255 && options[5] == 0 {
		index = options[6]
	}
	for _, b := range p.Branches {
		if b.Index != index {
			continue
		}
		out := b
		out.Skills = nil
		for _, s := range b.Skills {
			if s.Condition > 0 && s.Condition <= int32(level) {
				out.Skills = append(out.Skills, s)
			}
		}
		return out, nil
	}
	if index == 0 {
		return InitialBranch{}, nil
	}
	return InitialBranch{}, fmt.Errorf("creation preset %d absent from %s", index, p.Source.Path)
}

func (p Profession) SkillIsActive(id uint16) bool {
	def, ok := p.SkillDefinitions[id]
	if !ok {
		return false
	}
	kind := section(def.Cells, "[type]")
	return len(kind) == 1 && kind[0].Type == 6 && kind[0].Text == "[active]"
}

// Creation presets contain passives for the eventual growth branch. Sending
// them to growth0 can select branch-only replacement animations (e.g. priest
// Crusade19 selects custom animation134 instead of base RisingSlash90).
func (p Profession) InitialPassiveFitsGrowth(id uint16, growth byte) bool {
	def, ok := p.SkillDefinitions[id]
	if !ok {
		return true
	}
	kind := section(def.Cells, "[type]")
	if len(kind) != 1 || kind[0].Text != "[passive]" {
		return true
	}
	maximum := section(def.Cells, "[growtype maximum level]")
	return len(maximum) <= int(growth) || maximum[growth].Type != 0 || maximum[growth].Value > 0
}
