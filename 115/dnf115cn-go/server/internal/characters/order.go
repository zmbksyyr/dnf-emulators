package characters

import (
	"context"
	"database/sql"
	"encoding/binary"
	"fmt"
)

type OrderRequest struct {
	Mode, Option, FromKind, ToKind byte
	From, To                       uint32
}

func DecodeOrder(b []byte) (r OrderRequest, e error) {
	if len(b) != 16 {
		return r, fmt.Errorf("invalid roster order envelope")
	}
	r.Mode = b[0]
	off := 1
	if r.Mode == 0 {
		r.Option = b[off]
		off++
	} else {
		return r, fmt.Errorf("unsupported roster mode")
	}
	r.FromKind = b[off]
	r.From = binary.LittleEndian.Uint32(b[off+1:])
	r.ToKind = b[off+5]
	r.To = binary.LittleEndian.Uint32(b[off+6:])
	off += 10
	for _, v := range b[off:] {
		if v != 0 {
			return r, fmt.Errorf("unknown roster order tail")
		}
	}
	if r.Option > 1 || r.FromKind > 1 || r.ToKind > 1 {
		return r, fmt.Errorf("unsupported roster operation")
	}
	return
}

// Native14030ed30 inserts before/after a normal-list entry. Native140310aa0
// handles the distinct standing-model area (kind1, one-based slot).
// Neither endpoint is a permanent character ID.
func (s *Store) Reorder(ctx context.Context, r OrderRequest) error {
	rows, e := s.List(ctx)
	if e != nil {
		return e
	}
	resolve := func(kind byte, value uint32) int {
		for i, v := range rows {
			if kind == 0 && v.StandSlot == 0 && uint32(v.Slot) == value || kind == 1 && value > 0 && uint32(v.StandSlot) == value {
				return i
			}
		}
		return -1
	}
	from := resolve(r.FromKind, r.From)
	if from < 0 {
		return fmt.Errorf("source roster entry not owned")
	}
	if r.ToKind == 1 {
		if r.To < 1 || r.To > 8 {
			return fmt.Errorf("invalid standing position")
		}
		to := resolve(1, r.To)
		old := rows[from].StandSlot
		rows[from].StandSlot = byte(r.To)
		if to >= 0 && to != from {
			rows[to].StandSlot = old
		}
	} else {
		to := resolve(0, r.To)
		if to < 0 {
			// Exact55 standing->empty normal list sends target0 (captured
			// 00010102000000000000000000000000).140310c11..c2d builds
			// this special case when the normal-list vector is empty.
			ordinary := 0
			for _, row := range rows {
				if row.StandSlot == 0 {
					ordinary++
				}
			}
			if r.FromKind == 1 && r.To == 0 && ordinary == 0 {
				rows[from].StandSlot = 0
				_, e = s.persistLayout(ctx, rows)
				return e
			}
			return fmt.Errorf("target roster entry not owned")
		}
		if from != to {
			entry := rows[from]
			entry.StandSlot = 0
			rows = append(rows[:from], rows[from+1:]...)
			if from < to {
				to--
			}
			if r.Option == 1 {
				to++
			}
			rows = append(rows, Role{})
			copy(rows[to+1:], rows[to:])
			rows[to] = entry
		}
	}
	_, e = s.persistLayout(ctx, rows)
	return e
}
func layoutRows(rows []Role) []Role {
	// A standing move preserves the global row index.14030fc9a stores
	// that index in the standing map, while14030fd3f compacts only the
	// visible normal-list map, without decrementing its stored row IDs.
	// Moving standing entries to the end breaks a burst of drag requests.
	out := append([]Role(nil), rows...)
	for i := range out {
		out[i].Slot = uint16(i)
	}
	return out
}
func writeLayout(ctx context.Context, tx *sql.Tx, rows []Role) error {
	// Temporary internal slots avoid UNIQUE(account,slot) conflicts. Asset,
	// quest and skill ownership stays on the immutable characters.id key.
	for _, r := range rows {
		if _, e := tx.ExecContext(ctx, "UPDATE characters SET slot=? WHERE id=? AND account='local-stage1'", 1000+r.ID, r.ID); e != nil {
			return e
		}
	}
	for _, r := range rows {
		if _, e := tx.ExecContext(ctx, "UPDATE characters SET slot=? WHERE id=? AND account='local-stage1'", r.Slot, r.ID); e != nil {
			return e
		}
		if _, e := tx.ExecContext(ctx, "INSERT INTO character_roster_layout_v38 VALUES(?,?) ON CONFLICT(character_id) DO UPDATE SET stand_slot=excluded.stand_slot", r.ID, r.StandSlot); e != nil {
			return e
		}
	}
	return nil
}
func (s *Store) persistLayout(ctx context.Context, rows []Role) ([]Role, error) {
	rows = layoutRows(rows)
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return nil, e
	}
	defer tx.Rollback()
	if e = writeLayout(ctx, tx, rows); e != nil {
		return nil, e
	}
	return rows, tx.Commit()
}
