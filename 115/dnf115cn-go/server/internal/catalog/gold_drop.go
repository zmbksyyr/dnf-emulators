package catalog

// MonsterGold returns the old 1.1.0 ordinary gold-channel amount (channel 0).
// It uses the same Roll path and shared RNG ordering; a chance failure returns
// 0. The old [party member drop bonusrate] table is not part of this standard
// path. A01 does not implement the DungeonDrops GoldBasis profile override.
func (g Gameplay) MonsterGold(m Monster) (uint32, error) {
	rewards, e := g.RollOrdinary(m, 0, OrdinaryOptions{IncludeGold: true}, nil)
	if e != nil {
		return 0, e
	}
	for _, reward := range rewards {
		if reward.Item == 0 {
			return reward.Count, nil
		}
	}
	return 0, nil
}
