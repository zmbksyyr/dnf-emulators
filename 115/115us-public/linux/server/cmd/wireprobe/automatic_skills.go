package main

// automaticSkillRefresh re-sends the skill rows after the character's level
// changes. The source grants behind them are level-gated: an advancement's
// starter rows, and the awakening rows whose own [required level] can sit
// above the awakening threshold (the second awakening unlocks at 75 while part
// of its block is 85-level). Either block is enough reason to refresh, so a
// profession carrying only awakening grants still gets the frame.
func (w *worldSession) automaticSkillRefresh() ([]outboundPacket, error) {
	if w.characters == nil || w.characters.Learning == nil {
		return nil, nil
	}
	prof := w.characters.Catalog.Professions[w.role.Profession]
	hasGrants := len(prof.AdvancementSkills) > 0 || len(prof.AwakeningSkills) > 0
	if !hasGrants && w.characters.Rules.VariationGrowth == nil {
		return nil, nil
	}
	var plan []outboundPacket
	if hasGrants {
		p, err := w.characters.EntrySkills(w.role)
		if err != nil {
			return nil, err
		}
		plan = append(plan, outboundPacket{"automatic_skills_updated", 0, 19, p})
		plan, err = appendSkillPresetRestore(plan, w.characters, w.role, "skill_preset_restored_after_automatic_skills")
		if err != nil {
			return nil, err
		}
	}
	if w.characters.Rules.VariationGrowth != nil {
		p, err := w.characters.VariationRestore(w.role)
		if err != nil {
			return nil, err
		}
		if len(p) > 0 {
			plan = append(plan, outboundPacket{"level_vp_growth_updated", 1, 29, p})
		}
	}
	return plan, nil
}
