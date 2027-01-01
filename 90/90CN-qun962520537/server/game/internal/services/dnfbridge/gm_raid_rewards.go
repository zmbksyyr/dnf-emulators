package dnfbridge

import (
	"crypto/sha256"
	"encoding/json"
	"math"
	"time"

	"longheng.io/server/internal/modules/dnf/raid"
)

func (c *gmRaidRules) pool(phase, kind byte) []gmRaidPick {
	if c == nil {
		return nil
	}
	switch {
	case phase == 0 && kind == 1:
		return c.TeamReward1
	case phase == 0 && kind == 3:
		return c.RaidReward1
	case phase == 1 && kind == 1:
		return c.TeamReward2
	case phase == 1 && kind == 3:
		return c.RaidReward2
	}
	return nil
}

func drawGMRaidItem(pool []gmRaidPick, roll func(int64) (int64, error)) (gmRaidPick, error) {
	if len(pool) == 0 || roll == nil {
		return gmRaidPick{}, raid.ErrRewardReceipt
	}
	n, err := roll(gmRaidWeight)
	if err != nil || n < 0 || n >= gmRaidWeight {
		return gmRaidPick{}, raid.ErrRewardReceipt
	}
	remainder := gmRaidWeight
	for _, row := range pool {
		if row.Weight > 0 {
			remainder -= row.Weight
		}
	}
	for _, row := range pool {
		if row.Weight == -1 {
			row.Weight = remainder
		}
		n -= int64(row.Weight)
		if n < 0 {
			return row, nil
		}
	}
	return gmRaidPick{}, raid.ErrRewardReceipt
}

// Both card paths freeze the complete drop (including any extra gold item)
// into one existing receipt. A client asking to reveal a card can't reroll it.
// Explicit pool quantities are the amounts configured by the GM. Only the
// unmodified PVF/legacy paths below the callers use the baseline multiplier.
func (c *gmRaidRules) plan(catalog *pvfDungeonDropCatalog, phase, kind, rank byte, roll func(int64) (int64, error), now time.Time) (currentAntonRewardPlan, error) {
	typ := raidRewardChoiceNormal
	if kind == 3 {
		typ = "squad_item"
	}
	makePlan := func(row gmRaidPick) (currentAntonRewardPlan, error) {
		return buildRaidRewardHotPlan(catalog, raidRewardHotEntry{ItemID: row.ItemID, Count: row.Count, Weight: uint32(row.Weight)}, typ, rank, roll, now)
	}
	row, err := drawGMRaidItem(c.pool(phase, kind), roll)
	if err != nil {
		return currentAntonRewardPlan{}, err
	}
	plan, err := makePlan(row)
	if err != nil || row.Kind == 0 {
		return plan, err
	}
	plan.Choice.Flags = 1
	if len(c.AppendReward) > 0 {
		extra, err := drawGMRaidItem(c.AppendReward, roll)
		if err != nil {
			return currentAntonRewardPlan{}, err
		}
		bonus, err := makePlan(extra)
		if err != nil {
			return currentAntonRewardPlan{}, err
		}
		for _, item := range bonus.Rewards {
			merged := false
			for i := range plan.Rewards {
				dst := &plan.Rewards[i]
				if dst.Definition.ItemID != item.Definition.ItemID {
					continue
				}
				if uint64(dst.Count)+uint64(item.Count) > math.MaxUint16 {
					return currentAntonRewardPlan{}, raid.ErrRewardReceipt
				}
				dst.Count += item.Count
				merged = true
				break
			}
			if !merged {
				plan.Rewards = append(plan.Rewards, item)
			}
		}
		if len(plan.Rewards) > 255 {
			return currentAntonRewardPlan{}, raid.ErrRewardReceipt
		}
	}
	encoded, err := json.Marshal(struct {
		Choice  raid.AntonRewardChoice
		Rewards []currentBoosterReward
	}{plan.Choice, plan.Rewards})
	if err != nil {
		return currentAntonRewardPlan{}, err
	}
	plan.Fingerprint = sha256.Sum256(encoded)
	return plan, nil
}
