package characters

import (
	"context"
	"fmt"
)

// Read the already committed per-monster ledger. Settlement displays this sum
// but must not award it a second time. Prefix comparison has no LIKE wildcards.
func (s *Store) RunMonsterExperience(ctx context.Context, role int64, run string) (uint32, error) {
	if run == "" {
		return 0, nil
	}
	prefix := "death:" + run + ":"
	var n uint64
	e := s.db.QueryRowContext(ctx, `SELECT coalesce(sum(experience_delta),0) FROM gameplay_events WHERE character_id=? AND substr(event_key,1,?)=?`, role, len(prefix), prefix).Scan(&n)
	if e != nil {
		return 0, e
	}
	if n > uint64(^uint32(0)) {
		return 0, fmt.Errorf("run XP exceeds native field")
	}
	return uint32(n), nil
}
