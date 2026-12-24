package gamedata

import (
	"dfolan/internal/catalog"
	"dfolan/internal/mainmission"
	"fmt"
)

// MainMissions shares the already selected archive with the item catalog.
// Callers must propagate errors; there is no JSON or empty-list fallback.
func (s *Source) MainMissions(index catalog.ItemIndex) (*mainmission.Catalog, error) {
	if s == nil || s.archive == nil || index.Source.Checksum == "" || index.Source.Checksum != s.Snapshot().Checksum {
		return nil, fmt.Errorf("main mission source/index mismatch")
	}
	c, err := mainmission.Load(s.archive)
	if err != nil {
		return nil, err
	}
	for _, r := range c.DailyConfig.LimitBonusRewards {
		item, ok := index.Items[uint32(r.Item)]
		if !ok || item.Path == "" {
			return nil, fmt.Errorf("main mission bonus reward %d missing from selected source", r.Item)
		}
	}
	for _, track := range []mainmission.Track{c.Daily, c.Weekly} {
		var rewards []mainmission.Reward
		for _, m := range track.Missions {
			rewards = append(rewards, m.Rewards...)
		}
		for _, p := range track.PointRewards {
			for _, g := range p.Groups {
				rewards = append(rewards, g.Items...)
			}
		}
		for _, r := range rewards {
			item, ok := index.Items[uint32(r.Item)]
			if !ok || item.Path == "" {
				return nil, fmt.Errorf("main mission reward %d missing from selected source", r.Item)
			}
		}
	}
	c.SourceChecksum = index.Source.Checksum
	return c, nil
}
