package character

import (
	"context"
	"dfolauncher/gm/internal/servercompat/catalog"
	"dfolauncher/gm/internal/servercompat/inventory"
	"dfolauncher/gm/internal/servercompat/savecontract"
	"dfolauncher/gm/internal/servercompat/storage"
	"encoding/json"
	"fmt"
	"sort"
)

func OdysseyGiftCatalog(r *catalog.OdysseyGrowth) catalog.LootCatalog {
	c := catalog.LootCatalog{Items: map[uint32]catalog.LootItem{}}
	if r == nil {
		return c
	}
	c.Source.Checksum = r.Source
	for _, id := range r.Gifts {
		c.Items[id] = catalog.LootItem{ID: id, Kind: "stackable", Grade: 1, Rarity: 2, StackableType: "[booster]", StackLimit: 1, Script: r.Items[id]}
	}
	return c
}

func (s *ProgressionService) ApplyOdysseyGift(role storage.Character, level byte, id uint32) (json.RawMessage, json.RawMessage, error) {
	if s.Odyssey == nil || !OdysseyRole(role) || role.ConfigVersion != savecontract.Identity() || s.Odyssey.Gifts[level] != id {
		return nil, nil, fmt.Errorf("invalid Odyssey milestone")
	}
	var state State
	if e := json.Unmarshal(role.State, &state); e != nil {
		return nil, nil, e
	}
	if state.Level < level {
		return nil, nil, fmt.Errorf("Odyssey milestone level not reached")
	}
	a := inventory.Awarder{Catalog: OdysseyGiftCatalog(s.Odyssey), Rules: inventory.BagRules{Source: savecontract.Identity(), Slots: map[string][2]uint16{"[booster]": {65, 120}}, MissingStackLimit: 1}}
	raw, receipt, e := a.Grant(role.State, id, 1)
	if e != nil {
		return nil, nil, e
	}
	proof, e := json.Marshal(receipt)
	return raw, proof, e
}

// Each milestone has an independent receipt. A full bag does not roll back
// completed growth, and the unpaid gift is retried at the next login/clear.
func (s *ProgressionService) OdysseyGifts(ctx context.Context, role storage.Character) (storage.Character, bool, []error) {
	if s.Odyssey == nil || !OdysseyRole(role) {
		return role, false, nil
	}
	var state State
	if e := json.Unmarshal(role.State, &state); e != nil {
		return role, false, []error{e}
	}
	var levels []int
	for level := range s.Odyssey.Gifts {
		if state.Level >= level {
			levels = append(levels, int(level))
		}
	}
	sort.Ints(levels)
	changed := false
	var pending []error
	for _, n := range levels {
		level := byte(n)
		id := s.Odyssey.Gifts[level]
		next, applied, e := s.Store.CommitCharacterEvent(ctx, role.AccountID, role.ID, savecontract.Identity(), fmt.Sprintf("odyssey-level-gift:%d:%d", level, id), "odyssey-source-gift-v1", func(current storage.Character) (json.RawMessage, json.RawMessage, error) {
			return s.ApplyOdysseyGift(current, level, id)
		})
		if e != nil {
			pending = append(pending, fmt.Errorf("gift %d remains owed: %w", id, e))
			continue
		}
		next.WireID = role.WireID
		role = next
		changed = changed || applied
	}
	updated, applied, extraPending := s.odysseySourceRewards(ctx, role)
	role, changed = updated, changed || applied
	pending = append(pending, extraPending...)
	return role, changed, pending
}

// 按已落库的通关记录发放整章奖励，章节内物品与回执原子提交。
func (s *ProgressionService) odysseySourceRewards(ctx context.Context, role storage.Character) (storage.Character, bool, []error) {
	if s.Odyssey == nil || s.Odyssey.Rewards == nil {
		return role, false, nil
	}
	rules := s.Odyssey.Rewards
	base := catalog.LootCatalog{}
	base.Source.Checksum = rules.Source
	a := inventory.Awarder{Catalog: rules.StorageCatalog(base), Rules: inventory.BagRules{Source: rules.Source, Slots: map[string][2]uint16{"[booster]": {65, 120}, "[booster selection]": {65, 120}, "[waste]": {65, 120}}, MissingStackLimit: 1000}}
	completed := func(current storage.Character, required []uint32) (bool, error) {
		ids, err := s.odysseyCompleted(current)
		if err != nil {
			return false, err
		}
		seen := map[uint32]bool{}
		for _, id := range ids {
			seen[id] = true
		}
		for _, id := range required {
			if !seen[id] {
				return false, nil
			}
		}
		return true, nil
	}
	changed := false
	var pending []error
	grant := func(key string, required []uint32, rewards []catalog.OdysseyReward) {
		ok, err := completed(role, required)
		if err != nil {
			pending = append(pending, err)
			return
		}
		if !ok {
			return
		}
		next, applied, err := s.Store.CommitCharacterEvent(ctx, role.AccountID, role.ID, savecontract.Identity(), key, "odyssey-source-rewards-v1", func(current storage.Character) (json.RawMessage, json.RawMessage, error) {
			ok, err := completed(current, required)
			if err != nil {
				return nil, nil, err
			}
			if !ok || !OdysseyRole(current) {
				return nil, nil, fmt.Errorf("奥德赛奖励进度尚未满足")
			}
			raw := current.State
			var receipts []inventory.AwardReceipt
			for _, reward := range rewards {
				limit := a.Catalog.Items[reward.Template].StackLimit
				if limit == 0 {
					limit = a.Rules.MissingStackLimit
				}
				for remaining := reward.Amount; remaining > 0; {
					amount := min(remaining, limit)
					var receipt inventory.AwardReceipt
					raw, receipt, err = a.Grant(raw, reward.Template, amount)
					if err != nil {
						return nil, nil, err
					}
					receipts = append(receipts, receipt)
					remaining -= amount
				}
			}
			proof, err := json.Marshal(receipts)
			return raw, proof, err
		})
		if err != nil {
			pending = append(pending, fmt.Errorf("%s 待补发：%w", key, err))
			return
		}
		next.WireID = role.WireID
		role, changed = next, changed || applied
	}
	grant("odyssey-create-potion-10418028-v1", nil, rules.Creation)
	for _, chapter := range rules.Chapters {
		grant(fmt.Sprintf("odyssey-chapter-reward:%d", chapter.ID), chapter.Dungeons, chapter.Rewards)
	}
	var state State
	if err := json.Unmarshal(role.State, &state); err != nil {
		return role, changed, append(pending, err)
	}
	if state.Level >= 115 {
		grant("odyssey-complete-reward-v1", nil, rules.Graduation)
	}
	return role, changed, pending
}
