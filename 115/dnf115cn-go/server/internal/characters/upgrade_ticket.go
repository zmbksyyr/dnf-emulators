package characters

import (
	"bytes"
	"context"
	"database/sql"
	"encoding/binary"
	"fmt"
	"time"
)

// StackableDelta describes one stackable row deduction for an op80 upgrade
// ticket use (ticket, protection ticket, or future materials).
type StackableDelta struct {
	Slot     uint16
	Template uint32
	Before   uint32
	After    uint32
}

// StackableGrant describes one stackable reward granted by a destroyed
// paid-upgrade target. Merge=true tops up an existing bag slot from Before by
// Quantity; Merge=false inserts Quantity into a verified empty bag slot.
type StackableGrant struct {
	Slot     uint16
	Template uint32
	Before   uint32
	Quantity uint32
	Merge    bool
}

// UpgradeTicketCommit is one op80 receipt that must persist atomically:
// target 212-byte state update, one or more stackable deductions and a replay
// row of arbitrary length (4..2596). It intentionally does not reuse or alter
// op205's CommitEnhanceOnce (which enforces 32-byte responses and one source).
type UpgradeTicketCommit struct {
	CharacterID    int64
	OperationKey   string
	RequestHash    []byte // SHA-256 of the decoded op80 plain body
	Response       []byte // encoded 4B or 44B+ receipt to replay
	TargetItemID   int64
	TargetTemplate uint32
	TargetSpace    byte
	TargetSlot     uint16
	TargetBefore   []byte // 212-byte normalized state observed by handler
	TargetAfter    []byte // 212-byte state after reinforcement update
	Stackables     []StackableDelta
	// GoldCost/GoldBefore are set by 2B paid upgrades (zero for ticket paths).
	// The wallet is checked and deducted in the same transaction as the target
	// and material updates so replay cannot double-charge.
	GoldCost   uint32
	GoldBefore uint32
	// DestroyTarget deletes the target equipment row and its item satellite
	// rows atomically (paid upgrade penalty 3 without protection).
	DestroyTarget bool
	// StackableGrants are applied in the same transaction as the destruction
	// and deductions; replay returns the cached response without re-applying.
	StackableGrants []StackableGrant
}

// UpgradeTicketResult reports whether a stored replay hit instead of applying.
type UpgradeTicketResult struct {
	Replayed bool
	Response []byte
}

// CommitUpgradeTicketOnce atomically applies an op80 ticket result. Ordinary
// failure receipts (ticket consumed, level lowered or unchanged) follow the
// same path as success; validation failures never reach this function and are
// not stored. All checks happen inside the transaction.
func (s *Store) CommitUpgradeTicketOnce(ctx context.Context, c UpgradeTicketCommit) (UpgradeTicketResult, error) {
	var out UpgradeTicketResult
	if c.CharacterID <= 0 || c.OperationKey == "" || len(c.RequestHash) != 32 {
		return out, fmt.Errorf("invalid upgrade ticket commit identity")
	}
	if c.TargetItemID <= 0 || c.TargetTemplate == 0 || c.TargetSlot > 0x7fff || (c.TargetSpace != 0 && c.TargetSpace != 3) {
		return out, fmt.Errorf("invalid upgrade ticket commit target")
	}
	if len(c.TargetBefore) != 212 || len(c.TargetAfter) != 212 {
		return out, fmt.Errorf("upgrade ticket commit state must be 212 bytes")
	}
	if binary.LittleEndian.Uint32(c.TargetBefore[2:6]) != c.TargetTemplate ||
		binary.LittleEndian.Uint32(c.TargetAfter[2:6]) != c.TargetTemplate {
		return out, fmt.Errorf("upgrade ticket commit state template mismatch")
	}
	if len(c.Response) < 4 || len(c.Response) > 2596 {
		return out, fmt.Errorf("upgrade ticket commit response length %d out of range", len(c.Response))
	}
	if len(c.Stackables) == 0 {
		return out, fmt.Errorf("upgrade ticket commit requires at least one stackable deduction")
	}
	if c.GoldCost > 0 {
		if c.GoldBefore < c.GoldCost {
			return out, fmt.Errorf("upgrade ticket commit insufficient gold before=%d cost=%d", c.GoldBefore, c.GoldCost)
		}
	} else if c.GoldBefore != 0 {
		return out, fmt.Errorf("upgrade ticket commit gold before set without cost")
	}
	seen := map[uint16]StackableDelta{}
	for _, d := range c.Stackables {
		if d.Slot == 0 || d.Slot > 0x7fff || d.Template == 0 || d.Before == 0 || d.After >= d.Before {
			return out, fmt.Errorf("invalid upgrade ticket stackable deduction")
		}
		if _, dup := seen[d.Slot]; dup {
			return out, fmt.Errorf("duplicate upgrade ticket stackable slot %d", d.Slot)
		}
		seen[d.Slot] = d
	}
	if c.DestroyTarget && (len(c.Response) < 13 || c.Response[12] != 3) {
		return out, fmt.Errorf("upgrade ticket destroy target requires a failure_result=3 response")
	}
	grantSeen := map[uint16]bool{}
	for _, g := range c.StackableGrants {
		if g.Slot == 0 || g.Slot > 0x7fff || g.Template == 0 || g.Quantity == 0 {
			return out, fmt.Errorf("invalid upgrade ticket stackable grant")
		}
		if g.Merge {
			if g.Before == 0 || uint64(g.Before)+uint64(g.Quantity) > uint64(^uint32(0)) {
				return out, fmt.Errorf("invalid upgrade ticket stackable grant merge")
			}
		} else if g.Before != 0 {
			return out, fmt.Errorf("upgrade ticket stackable grant insert has non-zero before")
		}
		if grantSeen[g.Slot] {
			return out, fmt.Errorf("upgrade ticket stackable grant slot %d conflicts", g.Slot)
		}
		if d, deducted := seen[g.Slot]; deducted {
			// Rewards are applied after deductions in the same transaction: a
			// merge may top up the remaining quantity of a consumed stack (for
			// example 3037 paid material -> 3037 destruction reward), and an
			// insert may reuse a slot emptied by consuming that stack.
			if g.Merge {
				if d.After == 0 || d.Template != g.Template || d.After != g.Before {
					return out, fmt.Errorf("upgrade ticket stackable grant slot %d conflicts", g.Slot)
				}
			} else if d.After != 0 {
				return out, fmt.Errorf("upgrade ticket stackable grant slot %d conflicts", g.Slot)
			}
		}
		grantSeen[g.Slot] = true
	}

	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return out, e
	}
	defer tx.Rollback()

	var storedHash, storedResponse []byte
	e = tx.QueryRowContext(ctx, `SELECT request_hash,response FROM item_use_replay WHERE character_id=? AND operation_key=?`, c.CharacterID, c.OperationKey).Scan(&storedHash, &storedResponse)
	if e == nil {
		if !bytes.Equal(storedHash, c.RequestHash) {
			return out, fmt.Errorf("item use operation key already belongs to a different request")
		}
		if e = tx.Commit(); e != nil {
			return out, e
		}
		return UpgradeTicketResult{Replayed: true, Response: append([]byte(nil), storedResponse...)}, nil
	}
	if e != sql.ErrNoRows {
		return out, e
	}

	var targetTemplate uint32
	var targetDurability uint16
	e = tx.QueryRowContext(ctx, `SELECT template,durability FROM items WHERE id=? AND character_id=? AND space=? AND slot=?`,
		c.TargetItemID, c.CharacterID, int(c.TargetSpace), int(c.TargetSlot)).Scan(&targetTemplate, &targetDurability)
	if e == sql.ErrNoRows {
		return out, fmt.Errorf("equipment target missing or moved before upgrade ticket commit")
	}
	if e != nil {
		return out, e
	}
	if targetTemplate != c.TargetTemplate {
		return out, fmt.Errorf("equipment target template changed before upgrade ticket commit")
	}

	var existingState []byte
	e = tx.QueryRowContext(ctx, `SELECT state FROM item_growth WHERE item_id=? AND character_id=?`, c.TargetItemID, c.CharacterID).Scan(&existingState)
	if e == nil {
		if len(existingState) == 212 {
			normalized := append([]byte(nil), existingState...)
			binary.LittleEndian.PutUint16(normalized[0:2], c.TargetSlot)
			binary.LittleEndian.PutUint32(normalized[2:6], c.TargetTemplate)
			binary.LittleEndian.PutUint16(normalized[11:13], targetDurability)
			binary.LittleEndian.PutUint32(normalized[6:10], 0)
			existingState = normalized
		}
		if len(existingState) != 212 || !bytes.Equal(existingState, c.TargetBefore) {
			return out, fmt.Errorf("equipment state changed before upgrade ticket commit")
		}
	} else if e == sql.ErrNoRows {
		if targetStateHasGrowth(c.TargetBefore) {
			return out, fmt.Errorf("equipment state has unstored growth fields before upgrade ticket commit")
		}
	} else {
		return out, e
	}

	for _, d := range c.Stackables {
		var template uint32
		var quantity uint32
		e = tx.QueryRowContext(ctx, `SELECT template,quantity FROM stackable_items WHERE character_id=? AND slot=?`,
			c.CharacterID, int(d.Slot)).Scan(&template, &quantity)
		if e == sql.ErrNoRows {
			return out, fmt.Errorf("upgrade ticket consumable slot %d missing before commit", d.Slot)
		}
		if e != nil {
			return out, e
		}
		if template != d.Template || quantity != d.Before {
			return out, fmt.Errorf("upgrade ticket consumable slot %d changed before commit", d.Slot)
		}
		var changed sql.Result
		if d.After == 0 {
			changed, e = tx.ExecContext(ctx, `DELETE FROM stackable_items WHERE character_id=? AND slot=? AND template=? AND quantity=?`,
				c.CharacterID, int(d.Slot), d.Template, d.Before)
		} else {
			changed, e = tx.ExecContext(ctx, `UPDATE stackable_items SET quantity=? WHERE character_id=? AND slot=? AND template=? AND quantity=?`,
				d.After, c.CharacterID, int(d.Slot), d.Template, d.Before)
		}
		if e != nil {
			return out, e
		}
		if affected, e := changed.RowsAffected(); e != nil {
			return out, e
		} else if affected != 1 {
			return out, fmt.Errorf("upgrade ticket consumable slot %d changed before commit", d.Slot)
		}
	}

	if c.GoldCost > 0 {
		var gold uint32
		e = tx.QueryRowContext(ctx, `SELECT gold FROM wallets WHERE character_id=?`, c.CharacterID).Scan(&gold)
		if e == sql.ErrNoRows {
			return out, fmt.Errorf("upgrade ticket wallet missing before commit")
		}
		if e != nil {
			return out, e
		}
		if gold != c.GoldBefore {
			return out, fmt.Errorf("upgrade ticket wallet changed before commit: got %d want %d", gold, c.GoldBefore)
		}
		if gold < c.GoldCost {
			return out, fmt.Errorf("upgrade ticket insufficient gold: have %d cost %d", gold, c.GoldCost)
		}
		changed, e := tx.ExecContext(ctx, `UPDATE wallets SET gold=? WHERE character_id=? AND gold=?`, gold-c.GoldCost, c.CharacterID, c.GoldBefore)
		if e != nil {
			return out, e
		}
		if affected, e := changed.RowsAffected(); e != nil {
			return out, e
		} else if affected != 1 {
			return out, fmt.Errorf("upgrade ticket wallet changed before commit")
		}
	}

	for _, g := range c.StackableGrants {
		if g.Merge {
			var template, quantity uint32
			e = tx.QueryRowContext(ctx, `SELECT template,quantity FROM stackable_items WHERE character_id=? AND slot=?`,
				c.CharacterID, int(g.Slot)).Scan(&template, &quantity)
			if e == sql.ErrNoRows {
				return out, fmt.Errorf("upgrade ticket reward merge slot %d missing before commit", g.Slot)
			}
			if e != nil {
				return out, e
			}
			if template != g.Template || quantity != g.Before {
				return out, fmt.Errorf("upgrade ticket reward merge slot %d changed before commit", g.Slot)
			}
			after := g.Before + g.Quantity
			changed, execErr := tx.ExecContext(ctx, `UPDATE stackable_items SET quantity=? WHERE character_id=? AND slot=? AND template=? AND quantity=?`,
				after, c.CharacterID, int(g.Slot), g.Template, g.Before)
			if execErr != nil {
				return out, execErr
			}
			if affected, rowsErr := changed.RowsAffected(); rowsErr != nil {
				return out, rowsErr
			} else if affected != 1 {
				return out, fmt.Errorf("upgrade ticket reward merge slot %d changed before commit", g.Slot)
			}
			continue
		}
		var occupied int
		e = tx.QueryRowContext(ctx, `SELECT COUNT(*) FROM stackable_items WHERE character_id=? AND slot=?`, c.CharacterID, int(g.Slot)).Scan(&occupied)
		if e != nil {
			return out, e
		}
		if occupied != 0 {
			return out, fmt.Errorf("upgrade ticket reward slot %d already occupied by stackable", g.Slot)
		}
		e = tx.QueryRowContext(ctx, `SELECT COUNT(*) FROM items WHERE character_id=? AND space=0 AND slot=?`, c.CharacterID, int(g.Slot)).Scan(&occupied)
		if e != nil {
			return out, e
		}
		if occupied != 0 {
			return out, fmt.Errorf("upgrade ticket reward slot %d already occupied by equipment", g.Slot)
		}
		if _, e = tx.ExecContext(ctx, `INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(?,?,?,?)`,
			c.CharacterID, int(g.Slot), g.Template, g.Quantity); e != nil {
			return out, e
		}
	}

	now := time.Now().UTC().Format(time.RFC3339Nano)
	if c.DestroyTarget {
		if _, e = tx.ExecContext(ctx, `DELETE FROM item_random_options WHERE item_id=?`, c.TargetItemID); e != nil {
			return out, e
		}
		if _, e = tx.ExecContext(ctx, `DELETE FROM item_growth WHERE item_id=? AND character_id=?`, c.TargetItemID, c.CharacterID); e != nil {
			return out, e
		}
		changed, execErr := tx.ExecContext(ctx, `DELETE FROM items WHERE id=? AND character_id=? AND space=? AND slot=? AND template=?`,
			c.TargetItemID, c.CharacterID, int(c.TargetSpace), int(c.TargetSlot), c.TargetTemplate)
		if execErr != nil {
			return out, execErr
		}
		if affected, rowsErr := changed.RowsAffected(); rowsErr != nil {
			return out, rowsErr
		} else if affected != 1 {
			return out, fmt.Errorf("equipment target changed before destruction commit")
		}
	} else if _, e = tx.ExecContext(ctx, `INSERT INTO item_growth(item_id,character_id,state,updated_at) VALUES(?,?,?,?)
		ON CONFLICT(item_id) DO UPDATE SET character_id=excluded.character_id,state=excluded.state,updated_at=excluded.updated_at`,
		c.TargetItemID, c.CharacterID, c.TargetAfter, now); e != nil {
		return out, e
	}
	if _, e = tx.ExecContext(ctx, `INSERT INTO item_use_replay(character_id,operation_key,request_hash,response,created_at) VALUES(?,?,?,?,?)`,
		c.CharacterID, c.OperationKey, c.RequestHash, c.Response, now); e != nil {
		return out, e
	}
	if e = tx.Commit(); e != nil {
		return out, e
	}
	return UpgradeTicketResult{Response: append([]byte(nil), c.Response...)}, nil
}
