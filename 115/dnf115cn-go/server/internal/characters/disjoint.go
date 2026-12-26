package characters

import (
	"context"
	"database/sql"
	"fmt"
	"math"
)

// DisjointEquipment atomically removes one owned bag equipment instance and
// grants its already-resolved PVF stackable result. A lost response cannot
// duplicate the reward because a replay no longer owns the source instance.
func (s *Store) DisjointEquipment(ctx context.Context, role int64, sourceSlot uint16, sourceTemplate, rewardTemplate, rewardCount, stackLimit uint32, lower, upper uint16) (Item, error) {
	var out Item
	if role <= 0 || sourceSlot < 9 || sourceSlot > 64 || sourceTemplate == 0 || rewardTemplate == 0 || rewardCount == 0 || stackLimit != 0 && rewardCount > stackLimit || lower > upper {
		return out, fmt.Errorf("invalid disjoint transaction")
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return out, e
	}
	defer tx.Rollback()
	var sourceID int64
	var actual uint32
	if e = tx.QueryRowContext(ctx, "SELECT id,template FROM items WHERE character_id=? AND space=0 AND slot=?", role, sourceSlot).Scan(&sourceID, &actual); e != nil {
		return out, e
	}
	if actual != sourceTemplate {
		return out, fmt.Errorf("stale disjoint source")
	}
	var slot uint16
	var quantity uint32
	if stackLimit == 0 {
		e = tx.QueryRowContext(ctx, "SELECT slot,quantity FROM stackable_items WHERE character_id=? AND template=? AND slot BETWEEN ? AND ? ORDER BY slot LIMIT 1", role, rewardTemplate, lower, upper).Scan(&slot, &quantity)
	} else {
		e = tx.QueryRowContext(ctx, "SELECT slot,quantity FROM stackable_items WHERE character_id=? AND template=? AND slot BETWEEN ? AND ? AND quantity+?<=? ORDER BY slot LIMIT 1", role, rewardTemplate, lower, upper, rewardCount, stackLimit).Scan(&slot, &quantity)
	}
	if e == sql.ErrNoRows {
		for candidate := lower; candidate <= upper; candidate++ {
			var occupied int
			if e = tx.QueryRowContext(ctx, "SELECT (SELECT count(*) FROM stackable_items WHERE character_id=? AND slot=?)+(SELECT count(*) FROM items WHERE character_id=? AND space=0 AND slot=?)", role, candidate, role, candidate).Scan(&occupied); e != nil {
				return out, e
			}
			if occupied == 0 {
				slot = candidate
				break
			}
			if candidate == upper {
				break
			}
		}
		if slot == 0 {
			return out, fmt.Errorf("disjoint reward inventory full")
		}
		quantity = 0
	} else if e != nil {
		return out, e
	}
	if _, e = tx.ExecContext(ctx, "DELETE FROM items WHERE id=? AND character_id=?", sourceID, role); e != nil {
		return out, e
	}
	if uint64(quantity)+uint64(rewardCount) > math.MaxUint32 {
		return out, fmt.Errorf("disjoint reward quantity overflow")
	}
	after := quantity + rewardCount
	if _, e = tx.ExecContext(ctx, "INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(?,?,?,?) ON CONFLICT(character_id,slot) DO UPDATE SET template=excluded.template,quantity=excluded.quantity", role, slot, rewardTemplate, after); e != nil {
		return out, e
	}
	out = Item{Space: 0, Slot: slot, Template: rewardTemplate, Quantity: after}
	return out, tx.Commit()
}

// DisjointEquipmentBatch applies a current-client multi-select request as one
// transaction. Every source identity is checked before any item is removed.
func (s *Store) DisjointEquipmentBatch(ctx context.Context, role int64, sourceSlots []uint16, sourceTemplates []uint32, rewardTemplate, rewardCount, stackLimit uint32, lower, upper uint16) (Item, error) {
	var out Item
	if len(sourceSlots) == 0 || len(sourceSlots) != len(sourceTemplates) || role <= 0 || rewardTemplate == 0 || rewardCount == 0 || stackLimit != 0 && rewardCount > stackLimit || lower > upper {
		return out, fmt.Errorf("invalid disjoint batch")
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return out, e
	}
	defer tx.Rollback()
	ids := make([]int64, len(sourceSlots))
	seen := map[uint16]bool{}
	for index, slot := range sourceSlots {
		if slot < 9 || slot > 64 || sourceTemplates[index] == 0 || seen[slot] {
			return out, fmt.Errorf("invalid disjoint source endpoint")
		}
		seen[slot] = true
		var actual uint32
		if e = tx.QueryRowContext(ctx, "SELECT id,template FROM items WHERE character_id=? AND space=0 AND slot=?", role, slot).Scan(&ids[index], &actual); e != nil {
			return out, e
		}
		if actual != sourceTemplates[index] {
			return out, fmt.Errorf("stale disjoint batch source")
		}
	}
	var slot uint16
	var quantity uint32
	if stackLimit == 0 {
		e = tx.QueryRowContext(ctx, "SELECT slot,quantity FROM stackable_items WHERE character_id=? AND template=? AND slot BETWEEN ? AND ? ORDER BY slot LIMIT 1", role, rewardTemplate, lower, upper).Scan(&slot, &quantity)
	} else {
		e = tx.QueryRowContext(ctx, "SELECT slot,quantity FROM stackable_items WHERE character_id=? AND template=? AND slot BETWEEN ? AND ? AND quantity+?<=? ORDER BY slot LIMIT 1", role, rewardTemplate, lower, upper, rewardCount, stackLimit).Scan(&slot, &quantity)
	}
	if e == sql.ErrNoRows {
		for candidate := lower; candidate <= upper; candidate++ {
			var occupied int
			if e = tx.QueryRowContext(ctx, "SELECT (SELECT count(*) FROM stackable_items WHERE character_id=? AND slot=?)+(SELECT count(*) FROM items WHERE character_id=? AND space=0 AND slot=?)", role, candidate, role, candidate).Scan(&occupied); e != nil {
				return out, e
			}
			if occupied == 0 {
				slot = candidate
				break
			}
			if candidate == upper {
				break
			}
		}
		if slot == 0 {
			return out, fmt.Errorf("disjoint reward inventory full")
		}
		quantity = 0
	} else if e != nil {
		return out, e
	}
	if uint64(quantity)+uint64(rewardCount) > math.MaxUint32 {
		return out, fmt.Errorf("disjoint reward quantity overflow")
	}
	for _, id := range ids {
		if _, e = tx.ExecContext(ctx, "DELETE FROM items WHERE id=? AND character_id=?", id, role); e != nil {
			return out, e
		}
	}
	after := quantity + rewardCount
	if _, e = tx.ExecContext(ctx, "INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(?,?,?,?) ON CONFLICT(character_id,slot) DO UPDATE SET template=excluded.template,quantity=excluded.quantity", role, slot, rewardTemplate, after); e != nil {
		return out, e
	}
	out = Item{Space: 0, Slot: slot, Template: rewardTemplate, Quantity: after}
	return out, tx.Commit()
}
