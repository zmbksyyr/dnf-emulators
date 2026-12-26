package characters

import (
	"context"
	"database/sql"
	"fmt"
	"time"
)

// SpendFatigue records one source room charge once per run/room key. The
// characters.fatigue column is the persisted limit used by the select packet;
// fatigue_used is the current day's spent amount.
func (s *Store) SpendFatigue(ctx context.Context, role int64, key string, amount uint16) (used, limit uint16, charged bool, err error) {
	if role <= 0 || key == "" || amount == 0 {
		err = fmt.Errorf("invalid fatigue charge")
		return
	}
	if err = s.RefreshDailyFatigue(ctx, time.Now()); err != nil {
		return
	}
	tx, beginErr := s.db.BeginTx(ctx, nil)
	if beginErr != nil {
		err = beginErr
		return
	}
	defer tx.Rollback()
	if _, err = tx.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS fatigue_events(event_key TEXT PRIMARY KEY,character_id INTEGER NOT NULL,amount INTEGER NOT NULL)`); err != nil {
		return
	}
	var prior uint16
	err = tx.QueryRowContext(ctx, "SELECT amount FROM fatigue_events WHERE event_key=? AND character_id=?", key, role).Scan(&prior)
	if err == nil {
		err = tx.QueryRowContext(ctx, "SELECT fatigue_used,fatigue FROM characters WHERE id=?", role).Scan(&used, &limit)
		if err == nil {
			err = tx.Commit()
		}
		return
	}
	if err != sql.ErrNoRows {
		return
	}
	err = tx.QueryRowContext(ctx, "SELECT fatigue_used,fatigue FROM characters WHERE id=?", role).Scan(&used, &limit)
	if err != nil {
		return
	}
	if uint32(used)+uint32(amount) > uint32(limit) {
		err = fmt.Errorf("fatigue exhausted")
		return
	}
	used += amount
	if _, err = tx.ExecContext(ctx, "UPDATE characters SET fatigue_used=? WHERE id=?", used, role); err != nil {
		return
	}
	if _, err = tx.ExecContext(ctx, "INSERT INTO fatigue_events VALUES(?,?,?)", key, role, amount); err != nil {
		return
	}
	charged = true
	err = tx.Commit()
	return
}
