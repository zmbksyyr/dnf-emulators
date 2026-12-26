package characters

import (
	"context"
	"database/sql"
	"dnflocal/internal/catalog"
	"fmt"
	"time"
)

func (s *Store) OpenFatiguePotions(ctx context.Context) error {
	_, e := s.db.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS fatigue_potion_uses_v112(character_id INTEGER NOT NULL,template INTEGER NOT NULL,day TEXT NOT NULL,uses INTEGER NOT NULL,last_ms INTEGER NOT NULL,PRIMARY KEY(character_id,template))`)
	return e
}

// Consume and recover inside the same transaction. The caller supplies a rule
// projected from the exact source script, never the request's claimed amount.
func (s *Store) UseFatiguePotion(ctx context.Context, role int64, slot uint16, p catalog.FatiguePotion, dungeon bool, now time.Time) (item Item, used, limit uint16, err error) {
	if s.policy.DailyFatigueReset == nil {
		err = fmt.Errorf("fatigue calendar is required")
		return
	}
	validated, e := catalog.ParseFatiguePotion(p.Template, p.Source)
	if e != nil {
		err = e
		return
	}
	p = validated
	if dungeon && !p.Dungeon || !dungeon && !p.Village {
		err = fmt.Errorf("potion unavailable here")
		return
	}
	if p.Expires != "" {
		expires, e := time.ParseInLocation("2006-01-02 15:04:05", p.Expires, time.FixedZone("China", 8*3600))
		if e != nil || !now.Before(expires) {
			err = fmt.Errorf("potion expired")
			return
		}
	}
	if err = s.RefreshDailyFatigue(ctx, now); err != nil {
		return
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		err = e
		return
	}
	defer tx.Rollback()
	var level uint32
	var account string
	if err = tx.QueryRowContext(ctx, `SELECT fatigue_used,fatigue,level,account FROM characters WHERE id=?`, role).Scan(&used, &limit, &level, &account); err != nil {
		return
	}
	if account != "local-stage1" || level < p.MinimumLevel || used == 0 {
		err = fmt.Errorf("fatigue potion role/level/full check failed")
		return
	}
	today := s.policy.DailyFatigueReset.day(now)
	var day string
	var uses uint32
	var last int64
	err = tx.QueryRowContext(ctx, `SELECT day,uses,last_ms FROM fatigue_potion_uses_v112 WHERE character_id=? AND template=?`, role, p.Template).Scan(&day, &uses, &last)
	if err != nil && err != sql.ErrNoRows {
		return
	}
	err = nil
	if day > today || last > now.UnixMilli() {
		err = fmt.Errorf("fatigue potion clock moved backwards")
		return
	}
	if day < today {
		uses = 0
	}
	if uses >= p.DailyUses || last != 0 && now.UnixMilli()-last < int64(p.CooldownMS) {
		err = fmt.Errorf("fatigue potion daily limit/cooldown")
		return
	}
	item = Item{Slot: slot, Template: p.Template}
	if err = tx.QueryRowContext(ctx, `SELECT quantity FROM stackable_items WHERE character_id=? AND slot=? AND template=?`, role, slot, p.Template).Scan(&item.Quantity); err != nil {
		return
	}
	if item.Quantity == 0 {
		err = fmt.Errorf("empty potion")
		return
	}
	item.Quantity--
	if item.Quantity == 0 {
		_, err = tx.ExecContext(ctx, `DELETE FROM stackable_items WHERE character_id=? AND slot=?`, role, slot)
	} else {
		_, err = tx.ExecContext(ctx, `UPDATE stackable_items SET quantity=? WHERE character_id=? AND slot=?`, item.Quantity, role, slot)
	}
	if err != nil {
		return
	}
	if p.Amount >= used {
		used = 0
	} else {
		used -= p.Amount
	}
	if _, err = tx.ExecContext(ctx, `UPDATE characters SET fatigue_used=? WHERE id=?`, used, role); err != nil {
		return
	}
	if _, err = tx.ExecContext(ctx, `INSERT INTO fatigue_potion_uses_v112 VALUES(?,?,?,?,?) ON CONFLICT(character_id,template) DO UPDATE SET day=excluded.day,uses=excluded.uses,last_ms=excluded.last_ms`, role, p.Template, today, uses+1, now.UnixMilli()); err != nil {
		return
	}
	err = tx.Commit()
	return
}
