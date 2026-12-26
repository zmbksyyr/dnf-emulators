package main

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
)

func expertSkills55(store *characters.Store, r characters.Role, c catalog.Starter, g catalog.Gameplay, h catalog.Hotbar) ([2][]gamewire.Skill, []byte, error) {
	var trees [2][]gamewire.Skill
	ctx := context.Background()
	state, e := store.EnsureInitial(ctx, r, c)
	if e != nil {
		return trees, nil, e
	}
	state.Learned, e = store.LoadLearnedSkills(ctx, r.ID, c.Source.Checksum)
	if e != nil {
		return trees, nil, e
	}
	state.RemainingSP, e = store.RemainingSkillPoints(ctx, r.ID, r.Level, g)
	if e != nil {
		return trees, nil, e
	}
	layout, e := store.LoadSkillLayout(ctx, r.ID, c.Source.Checksum)
	if e != nil {
		return trees, nil, e
	}
	p, e := c.Profession(r.Profession)
	if e != nil {
		return trees, nil, e
	}
	trees, e = entrySkillTrees(p, state, h, layout)
	if e != nil {
		return trees, nil, e
	}
	body, e := gamewire.SkillInfo(r.Level, trees, state.RemainingSP)
	return trees, body, e
}
