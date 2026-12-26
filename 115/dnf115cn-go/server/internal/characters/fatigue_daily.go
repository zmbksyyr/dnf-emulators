package characters

import (
	"context"
	"fmt"
	"strconv"
	"strings"
	"time"
)

// The server calendar is explicit, independent of the Windows host timezone.
// It is a local operational policy, not an item/PVF balance override.
type FatigueResetPolicy struct {
	Hour             int `json:"hour"`
	UTCOffsetMinutes int `json:"utc_offset_minutes"`
}

func (p FatigueResetPolicy) day(t time.Time) string {
	return t.In(time.FixedZone("game", p.UTCOffsetMinutes*60)).Add(-time.Duration(p.Hour) * time.Hour).Format("2006-01-02")
}
func (s *Store) RefreshDailyFatigue(ctx context.Context, now time.Time) error {
	p := s.policy.DailyFatigueReset
	if p == nil {
		return nil
	}
	if p.Hour < 0 || p.Hour > 23 || p.UTCOffsetMinutes < -720 || p.UTCOffsetMinutes > 840 {
		return fmt.Errorf("invalid fatigue calendar")
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return e
	}
	defer tx.Rollback()
	for _, q := range []string{
		`CREATE TABLE IF NOT EXISTS fatigue_events(event_key TEXT PRIMARY KEY,character_id INTEGER NOT NULL,amount INTEGER NOT NULL)`,
		`CREATE TABLE IF NOT EXISTS fatigue_calendar_v110(character_id INTEGER PRIMARY KEY,day TEXT NOT NULL)`,
	} {
		if _, e = tx.ExecContext(ctx, q); e != nil {
			return e
		}
	}
	rows, e := tx.QueryContext(ctx, `SELECT c.id,c.fatigue_used,coalesce(f.day,'') FROM characters c LEFT JOIN fatigue_calendar_v110 f ON f.character_id=c.id WHERE c.account NOT LIKE 'deleted:%'`)
	if e != nil {
		return e
	}
	type state struct {
		id   int64
		used int
		day  string
	}
	var states []state
	for rows.Next() {
		var v state
		if e = rows.Scan(&v.id, &v.used, &v.day); e != nil {
			rows.Close()
			return e
		}
		states = append(states, v)
	}
	e = rows.Err()
	rows.Close()
	if e != nil {
		return e
	}
	today := p.day(now)
	for _, v := range states {
		if v.day == "" {
			// Old builds recorded a room's creation UnixNano in their idempotency key.
			// Recover each dated debit. Never erase unaccounted legacy consumption.
			er, e := tx.QueryContext(ctx, `SELECT event_key,amount FROM fatigue_events WHERE character_id=?`, v.id)
			if e != nil {
				return e
			}
			var total, current int
			known := true
			for er.Next() {
				var key string
				var n int
				if e = er.Scan(&key, &n); e != nil {
					er.Close()
					return e
				}
				total += n
				latest := int64(0)
				for _, part := range strings.FieldsFunc(key, func(r rune) bool { return r == '-' || r == ':' }) {
					if len(part) == 19 {
						if ns, err := strconv.ParseInt(part, 10, 64); err == nil && ns > latest {
							latest = ns
						}
					}
				}
				if latest == 0 {
					known = false
					continue
				}
				if p.day(time.Unix(0, latest)) >= today {
					current += n
				}
			}
			e = er.Err()
			er.Close()
			if e != nil {
				return e
			}
			if known && total == v.used {
				if _, e = tx.ExecContext(ctx, `UPDATE characters SET fatigue_used=? WHERE id=?`, current, v.id); e != nil {
					return e
				}
			}
			if _, e = tx.ExecContext(ctx, `INSERT INTO fatigue_calendar_v110 VALUES(?,?)`, v.id, today); e != nil {
				return e
			}
		} else if v.day < today {
			if _, e = tx.ExecContext(ctx, `UPDATE characters SET fatigue_used=0 WHERE id=?`, v.id); e != nil {
				return e
			}
			if _, e = tx.ExecContext(ctx, `UPDATE fatigue_calendar_v110 SET day=? WHERE character_id=?`, today, v.id); e != nil {
				return e
			}
		}
	}
	return tx.Commit()
}
func (s *Store) FatigueState(ctx context.Context, role int64) (used, limit uint16, err error) {
	err = s.db.QueryRowContext(ctx, `SELECT fatigue_used,fatigue FROM characters WHERE id=?`, role).Scan(&used, &limit)
	return
}
