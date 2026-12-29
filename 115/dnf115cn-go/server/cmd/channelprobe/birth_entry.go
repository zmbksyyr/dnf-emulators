package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
)

// A new character first uses the accepted minimal actor bootstrap. Send the
// richer inventory/skill/XP notifications only after its first FINISH_LOADING;
// those packets are updates to a loaded actor, not an entry-completion signal.
func splitBirthEntry(full []entryPacket, r characters.Role, state characters.InitialState, c catalog.Starter, h catalog.Hotbar) ([]entryPacket, []entryPacket, error) {
	p, e := c.Profession(r.Profession)
	if e != nil {
		return nil, nil, e
	}
	// 56.5 keeps the full state-backed entry prepared above. In particular, a
	// growth branch's initial grants are already persisted and must be sent in
	// BOTH actor_detail and NOTI19 on the first entry. Dropping them here left
	// new characters with only the base eight skills until a later refresh.
	entry565 := false
	for _, packet := range full {
		if packet.Name == "actor_detail" && gamewire.IsEntry565ActorDetail(packet.Body) {
			entry565 = true
		}
	}
	if entry565 {
		return full, nil, nil
	}
	boot := state
	boot.Skills = p.Skills
	boot.PresetSkillIDs = nil
	core, e := prepareEntry(r, boot, c, h)
	if e != nil {
		return nil, nil, e
	}
	for i := range core {
		if core[i].Name == "actor_placement" || core[i].Name == "area_actor_binding" || core[i].Name == "actor_basic" {
			for _, v := range full {
				if v.Name == core[i].Name {
					core[i] = v
				}
			}
		}
	}
	var deferred []entryPacket
	var withVault []entryPacket
	for _, p := range core {
		withVault = append(withVault, p)
		if p.Name == "actor_basic" {
			for _, v := range full {
				if v.Name == "personal_vault_initialized" {
					withVault = append(withVault, v)
				}
			}
		}
	}
	core = withVault
	for _, v := range full {
		switch v.Name {
		case "inventory_restored", "worn_restored", "initial_skills", "experience_restored":
			deferred = append(deferred, v)
		}
	}
	return core, deferred, nil
}
