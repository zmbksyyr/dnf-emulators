package characters

import (
	"context"
	"database/sql"
	"fmt"
)

func grantQuestStack(ctx context.Context, tx *sql.Tx, role int64, template, amount, limit uint32, ranges ...[2]uint16) ([]Item, error) {
	if amount == 0 {
		return nil, fmt.Errorf("invalid stackable award")
	}
	// Like placeStackable, omitted PVF [stack limit] means no source cap.
	// Retain the native quantity width and never wrap its arithmetic.
	if limit == 0 {
		limit = ^uint32(0)
	}
	bounds := [2]uint16{65, 120}
	if len(ranges) > 0 {
		bounds = ranges[0]
	}
	if bounds[0] < 9 || bounds[1] < bounds[0] || bounds[1] > 344 {
		return nil, fmt.Errorf("invalid quest reward page")
	}
	var out []Item
	for slot := bounds[0]; slot <= bounds[1] && amount > 0; slot++ {
		var occupied int
		if e := tx.QueryRowContext(ctx, "SELECT count(*) FROM items WHERE character_id=? AND space=0 AND slot=?", role, slot).Scan(&occupied); e != nil {
			return nil, e
		}
		if occupied != 0 {
			continue
		}
		var id, n uint32
		e := tx.QueryRowContext(ctx, "SELECT template,quantity FROM stackable_items WHERE character_id=? AND slot=?", role, slot).Scan(&id, &n)
		if e != nil && e != sql.ErrNoRows {
			return nil, e
		}
		if e == nil && (id != template || n >= limit) {
			continue
		}
		add := amount
		if add > limit-n {
			add = limit - n
		}
		n += add
		amount -= add
		if _, e = tx.ExecContext(ctx, "INSERT INTO stackable_items VALUES(?,?,?,?) ON CONFLICT(character_id,slot) DO UPDATE SET quantity=excluded.quantity", role, slot, template, n); e != nil {
			return nil, e
		}
		out = append(out, Item{Slot: slot, Template: template, Quantity: n})
	}
	if amount > 0 {
		return nil, fmt.Errorf("consumable bag full")
	}
	return out, nil
}
