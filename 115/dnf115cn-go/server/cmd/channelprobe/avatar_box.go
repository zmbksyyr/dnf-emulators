package main

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"fmt"
	"time"
)

func openAvatarBox(s *characters.Store, role characters.Role, template uint32, p []byte, c catalog.AvatarBoxes) (characters.Item, []characters.BoosterGranted, error) {
	var empty characters.Item
	box, ok := c.Boxes[template]
	if !ok || len(p) < 8 {
		return empty, nil, fmt.Errorf("avatar box not sourced")
	}
	if uint32(role.Level) < box.MinimumLevel {
		return empty, nil, fmt.Errorf("box minimum level not reached")
	}
	var choice *catalog.BoxChoice
	for i := range box.Categories {
		one := &box.Categories[i]
		if one.Category == p[6] && one.Subcategory == p[7] {
			if choice != nil {
				return empty, nil, fmt.Errorf("ambiguous avatar category")
			}
			choice = one
		}
	}
	if choice == nil {
		return empty, nil, fmt.Errorf("avatar category absent from source")
	}
	var templates []uint32
	for _, row := range choice.Rows {
		templates = append(templates, uint32(row[0]))
	}
	req, e := gamewire.DecodeAvatarBox(p, templates)
	if e != nil {
		return empty, nil, e
	}
	var rewards []characters.BoosterReward
	for i, id := range req.Templates {
		def, ok := c.Items[id]
		if !ok {
			return empty, nil, fmt.Errorf("avatar source missing")
		}
		valid := false
		for _, option := range def.Options {
			valid = valid || option == req.Options[i]
		}
		if !valid {
			return empty, nil, fmt.Errorf("invalid source avatar option for %d", id)
		}
		rewards = append(rewards, characters.BoosterReward{Template: id, Count: 1, Avatar: true, Durability: req.Options[i]})
	}
	return s.UseBooster(context.Background(), characters.BoosterUse{Role: role.ID, Slot: req.Slot, Template: template, Count: 1, Origin: fmt.Sprintf("avatar-box:%d:%d", role.ID, time.Now().UnixNano()), Rewards: rewards})
}
