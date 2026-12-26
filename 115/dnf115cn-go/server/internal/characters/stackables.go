package characters

import (
	"context"
	"database/sql"
	"dnflocal/internal/catalog"
	"fmt"
)

func (s *Store) CollectStackable(ctx context.Context, role int64, origin string, template, limit uint32, ranges ...[2]uint16) (Item, error) {
	out := Item{Template: template}
	// Old 1.1.0 sub_14143BEA0 returns hasLimit=0/limit=0 for missing or zero
	// [stack limit], and callers resolve it through runtime config +0x53C
	// (1,000,000). Resolve the same way at the pickup entry as a fallback;
	// imported ordinary stackables already carry DefaultStackLimit explicitly.
	limit = catalog.EffectiveStackLimit(limit)
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return out, e
	}
	defer tx.Rollback()
	var stored uint32
	e = tx.QueryRowContext(ctx, "SELECT slot,template FROM stackable_pickups WHERE origin=? AND character_id=?", origin, role).Scan(&out.Slot, &stored)
	if e == nil {
		if stored != template {
			return out, fmt.Errorf("pickup receipt conflict")
		}
		e = tx.QueryRowContext(ctx, "SELECT quantity FROM stackable_items WHERE character_id=? AND slot=? AND template=?", role, out.Slot, template).Scan(&out.Quantity)
		return out, e
	}
	if e != sql.ErrNoRows {
		return out, e
	}
	e = tx.QueryRowContext(ctx, "SELECT slot,quantity FROM stackable_items WHERE character_id=? AND template=? AND quantity<? ORDER BY slot LIMIT 1", role, template, limit).Scan(&out.Slot, &out.Quantity)
	if e == sql.ErrNoRows {
		used := map[uint16]bool{}
		rows, e := tx.QueryContext(ctx, "SELECT slot FROM stackable_items WHERE character_id=?", role)
		if e != nil {
			return out, e
		}
		for rows.Next() {
			var n uint16
			if e = rows.Scan(&n); e != nil {
				rows.Close()
				return out, e
			}
			used[n] = true
		}
		e = rows.Err()
		rows.Close()
		if e != nil {
			return out, e
		}
		bounds := [2]uint16{65, 120}
		if len(ranges) > 0 {
			bounds = ranges[0]
		}
		if bounds[0] < 9 || bounds[1] < bounds[0] || bounds[1] > 344 {
			return out, fmt.Errorf("invalid source item bag range")
		}
		out.Slot = bounds[0]
		for out.Slot <= bounds[1] && used[out.Slot] {
			out.Slot++
		}
		if out.Slot > bounds[1] {
			return out, fmt.Errorf("consumable bag full")
		}
	} else if e != nil {
		return out, e
	}
	if out.Quantity >= limit {
		return out, fmt.Errorf("stack quantity overflow")
	}
	out.Quantity++
	if _, e = tx.ExecContext(ctx, "INSERT INTO stackable_items VALUES(?,?,?,?) ON CONFLICT(character_id,slot) DO UPDATE SET quantity=excluded.quantity", role, out.Slot, template, out.Quantity); e != nil {
		return out, e
	}
	if _, e = tx.ExecContext(ctx, "INSERT INTO stackable_pickups VALUES(?,?,?,?)", origin, role, out.Slot, template); e != nil {
		return out, e
	}
	return out, tx.Commit()
}
