package quest

import (
	"context"
	"fmt"
)

// CompletionExperience previews the source reward of this dungeon's actual
// accepted, completed objective. Never grant it at result display; CMD34 owns
// the transaction, and NOTI35 can be retransmitted without changing assets.
func (s *Session) CompletionExperience(id uint16) (uint32, error) {
	if id == 0 {
		return 0, nil
	}
	d, ok := s.Catalog.Quests[uint32(id)]
	if !ok {
		return 0, fmt.Errorf("result quest missing from source")
	}
	total, e := s.Store.TotalExperience(context.Background(), s.Role.ID)
	if e != nil {
		return 0, e
	}
	current := *s
	current.Role.Level = s.Gameplay.Level(total)
	states, e := s.Store.Quests(context.Background(), s.Role.ID, s.Catalog.Source.Checksum)
	if e != nil {
		return 0, e
	}
	for _, q := range states {
		if q.ID == id && q.Status == "accepted" && q.Remaining == 0 {
			r, e := current.reward(d)
			return r.Experience, e
		}
	}
	return 0, nil
}
