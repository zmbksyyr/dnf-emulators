package characters

import (
	"context"
	"database/sql"
	"fmt"
)

func (s *Store) TutorialReward(ctx context.Context, role int64, source string, stage, template, amount, limit uint32) (Item, error) {
	out := Item{Template: template}
	if amount == 0 || amount > limit {
		return out, fmt.Errorf("invalid source tutorial reward")
	}
	if _, e := s.db.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS tutorial_rewards(character_id INTEGER NOT NULL,source TEXT NOT NULL,stage INTEGER NOT NULL,slot INTEGER NOT NULL,template INTEGER NOT NULL,PRIMARY KEY(character_id,source,stage))`); e != nil {
		return out, e
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return out, e
	}
	defer tx.Rollback()
	var id uint32
	e = tx.QueryRowContext(ctx, "SELECT slot,template FROM tutorial_rewards WHERE character_id=? AND source=? AND stage=?", role, source, stage).Scan(&out.Slot, &id)
	if e == nil {
		if id != template {
			return out, fmt.Errorf("tutorial reward identity changed")
		}
		e = tx.QueryRowContext(ctx, "SELECT quantity FROM stackable_items WHERE character_id=? AND slot=? AND template=?", role, out.Slot, template).Scan(&out.Quantity)
		if e == sql.ErrNoRows {
			out.Template = 0
			return out, nil
		}
		return out, e
	}
	if e != sql.ErrNoRows {
		return out, e
	}
	for slot := uint16(3); slot <= 8; slot++ {
		var count int
		if e = tx.QueryRowContext(ctx, "SELECT count(*) FROM stackable_items WHERE character_id=? AND slot=?", role, slot).Scan(&count); e != nil {
			return out, e
		}
		if count == 0 {
			out.Slot = slot
			break
		}
	}
	if out.Slot == 0 {
		return out, fmt.Errorf("tutorial quick slots full")
	}
	out.Quantity = amount
	if _, e = tx.ExecContext(ctx, "INSERT INTO stackable_items VALUES(?,?,?,?)", role, out.Slot, template, amount); e != nil {
		return out, e
	}
	if _, e = tx.ExecContext(ctx, "INSERT INTO tutorial_rewards VALUES(?,?,?,?,?)", role, source, stage, out.Slot, template); e != nil {
		return out, e
	}
	return out, tx.Commit()
}
func (s *Store) ConsumeStackable(ctx context.Context, role int64, slot uint16, template uint32) (Item, error) {
	out := Item{Slot: slot, Template: template}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return out, e
	}
	defer tx.Rollback()
	if e = tx.QueryRowContext(ctx, "SELECT quantity FROM stackable_items WHERE character_id=? AND slot=? AND template=?", role, slot, template).Scan(&out.Quantity); e != nil {
		return out, e
	}
	if out.Quantity == 0 {
		return out, fmt.Errorf("empty stack")
	}
	out.Quantity--
	if out.Quantity == 0 {
		_, e = tx.ExecContext(ctx, "DELETE FROM stackable_items WHERE character_id=? AND slot=? AND template=?", role, slot, template)
	} else {
		_, e = tx.ExecContext(ctx, "UPDATE stackable_items SET quantity=? WHERE character_id=? AND slot=? AND template=?", out.Quantity, role, slot, template)
	}
	if e != nil {
		return out, e
	}
	return out, tx.Commit()
}
