package characters

import (
	"context"
	"fmt"
)

const BagSortSlots = 380

type BagSortMove struct {
	OldSlot  uint16 `json:"old_slot"`
	NewSlot  uint16 `json:"new_slot"`
	Template uint32 `json:"template"`
	Quantity uint32 `json:"quantity"`
}

type BagSortResult struct {
	RowsMoved int           `json:"rows_moved"`
	Moved     []BagSortMove `json:"moved"`
}

func validateSlotPermutation(p [BagSortSlots]uint16) error {
	var seen [BagSortSlots]bool
	for old, next := range p {
		if int(next) >= BagSortSlots {
			return fmt.Errorf("bag sort target %d for old slot %d out of range", next, old)
		}
		if seen[next] {
			return fmt.Errorf("bag sort permutation duplicates target slot %d", next)
		}
		seen[next] = true
	}
	return nil
}

// SortStackableByPermutation applies CMD20's p[oldSlot] = newSlot permutation
// to stackable_items in one transaction. It only changes slot and keeps every
// row's template and quantity intact. A full permutation cannot be applied as
// a chain of in-place updates (unique (character_id,slot)), so moved rows are
// parked on distinct negative slots before landing on their final slots.
func (s *Store) SortStackableByPermutation(ctx context.Context, role int64, p [BagSortSlots]uint16) (BagSortResult, error) {
	var out BagSortResult
	if err := validateSlotPermutation(p); err != nil {
		return out, err
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return out, e
	}
	defer tx.Rollback()

	rows, e := tx.QueryContext(ctx, "SELECT slot,template,quantity FROM stackable_items WHERE character_id=? ORDER BY slot", role)
	if e != nil {
		return out, e
	}
	type row struct {
		slot     int64
		template uint32
		quantity uint32
	}
	var stored []row
	untouchedTargets := map[uint16]bool{}
	for rows.Next() {
		var r row
		if e = rows.Scan(&r.slot, &r.template, &r.quantity); e != nil {
			rows.Close()
			return out, e
		}
		stored = append(stored, r)
		if r.slot < 0 || r.slot >= BagSortSlots {
			// Rows outside the 380-slot main inventory permutation stay put;
			// no moved stack may land on one of them.
			if r.slot >= 0 && r.slot <= 0xffff {
				untouchedTargets[uint16(r.slot)] = true
			}
		}
	}
	if e = rows.Err(); e != nil {
		rows.Close()
		return out, e
	}
	rows.Close()

	type plan struct {
		row     row
		oldSlot uint16
		newSlot uint16
		temp    int64
	}
	var moves []plan
	for _, r := range stored {
		if r.slot < 0 || r.slot >= BagSortSlots {
			continue
		}
		oldSlot := uint16(r.slot)
		newSlot := p[oldSlot]
		if oldSlot == newSlot {
			continue
		}
		if untouchedTargets[newSlot] {
			return out, fmt.Errorf("bag sort target slot %d is occupied by an unmoved stack", newSlot)
		}
		moves = append(moves, plan{row: r, oldSlot: oldSlot, newSlot: newSlot, temp: -1000 - int64(oldSlot)})
	}
	if len(moves) == 0 {
		if e = tx.Commit(); e != nil {
			return out, e
		}
		return out, nil
	}

	// A non-stackable item in main inventory space 0 also occupies a visible
	// slot. CMD20's permutation only moves stackable_items in 2A/2C scope.
	for _, m := range moves {
		var occupied int
		if e = tx.QueryRowContext(ctx, "SELECT count(*) FROM items WHERE character_id=? AND space=0 AND slot=?", role, m.newSlot).Scan(&occupied); e != nil {
			return out, e
		}
		if occupied != 0 {
			return out, fmt.Errorf("bag sort target slot %d is occupied by a non-stackable item", m.newSlot)
		}
	}

	for _, m := range moves {
		res, execErr := tx.ExecContext(ctx,
			"UPDATE stackable_items SET slot=? WHERE character_id=? AND slot=? AND template=? AND quantity=?",
			m.temp, role, m.oldSlot, m.row.template, m.row.quantity)
		if execErr != nil {
			return out, execErr
		}
		if n, _ := res.RowsAffected(); n != 1 {
			return out, fmt.Errorf("bag sort temp move old slot %d affected %d rows", m.oldSlot, n)
		}
	}
	for _, m := range moves {
		res, execErr := tx.ExecContext(ctx,
			"UPDATE stackable_items SET slot=? WHERE character_id=? AND slot=? AND template=? AND quantity=?",
			m.newSlot, role, m.temp, m.row.template, m.row.quantity)
		if execErr != nil {
			return out, execErr
		}
		if n, _ := res.RowsAffected(); n != 1 {
			return out, fmt.Errorf("bag sort final move new slot %d affected %d rows", m.newSlot, n)
		}
		out.Moved = append(out.Moved, BagSortMove{OldSlot: m.oldSlot, NewSlot: m.newSlot, Template: m.row.template, Quantity: m.row.quantity})
	}

	// Keep pickup receipts attached to the moved stack when the table exists.
	var pickupTable int
	if e = tx.QueryRowContext(ctx, "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='stackable_pickups'").Scan(&pickupTable); e != nil {
		return out, e
	}
	if pickupTable != 0 {
		for _, m := range moves {
			if _, e = tx.ExecContext(ctx,
				"UPDATE stackable_pickups SET slot=? WHERE character_id=? AND slot=? AND template=?",
				m.newSlot, role, m.oldSlot, m.row.template); e != nil {
				return out, e
			}
		}
	}

	out.RowsMoved = len(out.Moved)
	if e = tx.Commit(); e != nil {
		return out, e
	}
	return out, nil
}
