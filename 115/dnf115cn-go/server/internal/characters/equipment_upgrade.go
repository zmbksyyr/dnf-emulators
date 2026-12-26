package characters

import (
	"bytes"
	"context"
	"database/sql"
	"encoding/binary"
	"fmt"
	"time"
)

// EquipmentUpgradeCommit is one op2135 success receipt. It changes the target
// equipment template in both items and item_growth, optionally clears the
// random-option state region [154:175] for 领域之主 armor results (which remove
// attributes 1~4 and their item_random_options row), deducts one or more bag
// stackables, optionally deducts gold, and writes a replay row in a single
// transaction. Failure paths are never committed.
type EquipmentUpgradeCommit struct {
	CharacterID        int64
	OperationKey       string
	RequestHash        []byte
	Response           []byte
	TargetItemID       int64
	TargetTemplate     uint32
	ResultTemplate     uint32
	TargetSpace        byte
	TargetSlot         uint16
	TargetBefore       []byte
	TargetAfter        []byte
	ClearRandomOptions bool
	Stackables         []StackableDelta
	GoldBefore         uint32
	GoldCost           uint32
}

type EquipmentUpgradeResult struct {
	Response []byte
	Replayed bool
}

func (s *Store) CommitEquipmentUpgradeOnce(ctx context.Context, c EquipmentUpgradeCommit) (EquipmentUpgradeResult, error) {
	var out EquipmentUpgradeResult
	if c.CharacterID <= 0 || c.OperationKey == "" || len(c.RequestHash) != 32 {
		return out, fmt.Errorf("invalid equipment upgrade commit identity")
	}
	if len(c.Response) != 8 || c.Response[0] != 1 {
		return out, fmt.Errorf("invalid equipment upgrade commit response")
	}
	if c.TargetItemID <= 0 || c.TargetTemplate == 0 || c.ResultTemplate == 0 ||
		c.TargetTemplate == c.ResultTemplate || c.TargetSlot > 0x7fff ||
		(c.TargetSpace != 0 && c.TargetSpace != 3) {
		return out, fmt.Errorf("invalid equipment upgrade commit target")
	}
	if len(c.TargetBefore) != 212 || len(c.TargetAfter) != 212 {
		return out, fmt.Errorf("equipment upgrade commit state must be 212 bytes")
	}
	if binary.LittleEndian.Uint32(c.TargetBefore[2:6]) != c.TargetTemplate ||
		binary.LittleEndian.Uint32(c.TargetAfter[2:6]) != c.ResultTemplate {
		return out, fmt.Errorf("equipment upgrade commit state template mismatch")
	}
	for i := 0; i < 212; i++ {
		if i >= 2 && i < 6 {
			continue
		}
		if c.ClearRandomOptions && i >= 154 && i < 175 {
			if c.TargetAfter[i] != 0 {
				return out, fmt.Errorf("equipment upgrade commit random option state bytes %d must be zero after clear", i)
			}
			continue
		}
		if c.TargetBefore[i] != c.TargetAfter[i] {
			return out, fmt.Errorf("equipment upgrade commit may only change state template bytes")
		}
	}
	if c.GoldCost > 0 && c.GoldBefore < c.GoldCost {
		return out, fmt.Errorf("invalid equipment upgrade commit gold")
	}
	seenSlots := make(map[uint16]struct{}, len(c.Stackables))
	for _, d := range c.Stackables {
		if d.Slot == 0 || d.Template == 0 || d.Before == 0 || d.After >= d.Before {
			return out, fmt.Errorf("invalid equipment upgrade commit stackable deduction")
		}
		if _, dup := seenSlots[d.Slot]; dup {
			return out, fmt.Errorf("duplicate equipment upgrade commit stackable slot %d", d.Slot)
		}
		seenSlots[d.Slot] = struct{}{}
	}

	tx, err := s.db.BeginTx(ctx, nil)
	if err != nil {
		return out, err
	}
	defer tx.Rollback()

	var storedHash, storedResponse []byte
	err = tx.QueryRowContext(ctx, `SELECT request_hash,response FROM item_use_replay WHERE character_id=? AND operation_key=?`,
		c.CharacterID, c.OperationKey).Scan(&storedHash, &storedResponse)
	if err == nil {
		if !bytes.Equal(storedHash, c.RequestHash) {
			return out, fmt.Errorf("item use operation key already belongs to a different request")
		}
		if err = tx.Commit(); err != nil {
			return out, err
		}
		return EquipmentUpgradeResult{Replayed: true, Response: append([]byte(nil), storedResponse...)}, nil
	}
	if err != sql.ErrNoRows {
		return out, err
	}

	var targetTemplate uint32
	var targetDurability uint16
	err = tx.QueryRowContext(ctx, `SELECT template,durability FROM items WHERE id=? AND character_id=? AND space=? AND slot=?`,
		c.TargetItemID, c.CharacterID, int(c.TargetSpace), int(c.TargetSlot)).Scan(&targetTemplate, &targetDurability)
	if err == sql.ErrNoRows {
		return out, fmt.Errorf("equipment upgrade target missing or moved before commit")
	}
	if err != nil {
		return out, err
	}
	if targetTemplate != c.TargetTemplate {
		return out, fmt.Errorf("equipment upgrade target template changed before commit")
	}

	var growthCharID int64
	var existingState []byte
	err = tx.QueryRowContext(ctx, `SELECT character_id,state FROM item_growth WHERE item_id=?`, c.TargetItemID).Scan(&growthCharID, &existingState)
	if err == nil {
		if growthCharID != c.CharacterID {
			return out, fmt.Errorf("equipment upgrade growth row belongs to another character")
		}
		if len(existingState) != 212 {
			return out, fmt.Errorf("equipment upgrade growth state length changed before commit")
		}
		normalized := append([]byte(nil), existingState...)
		binary.LittleEndian.PutUint16(normalized[0:2], c.TargetSlot)
		binary.LittleEndian.PutUint32(normalized[2:6], c.TargetTemplate)
		binary.LittleEndian.PutUint16(normalized[11:13], targetDurability)
		binary.LittleEndian.PutUint32(normalized[6:10], 0)
		if !bytes.Equal(normalized, c.TargetBefore) {
			return out, fmt.Errorf("equipment upgrade state changed before commit")
		}
	} else if err == sql.ErrNoRows {
		if targetStateHasGrowth(c.TargetBefore) || binary.LittleEndian.Uint64(c.TargetBefore[167:175]) != 0 {
			return out, fmt.Errorf("equipment upgrade state has unstored growth fields before commit")
		}
	} else {
		return out, err
	}

	for _, d := range c.Stackables {
		var template uint32
		var quantity uint32
		err = tx.QueryRowContext(ctx, `SELECT template,quantity FROM stackable_items WHERE character_id=? AND slot=?`,
			c.CharacterID, int(d.Slot)).Scan(&template, &quantity)
		if err == sql.ErrNoRows {
			return out, fmt.Errorf("equipment upgrade consumable slot %d missing before commit", d.Slot)
		}
		if err != nil {
			return out, err
		}
		if template != d.Template || quantity != d.Before {
			return out, fmt.Errorf("equipment upgrade consumable slot %d changed before commit", d.Slot)
		}
		var changed sql.Result
		if d.After == 0 {
			changed, err = tx.ExecContext(ctx, `DELETE FROM stackable_items WHERE character_id=? AND slot=? AND template=? AND quantity=?`,
				c.CharacterID, int(d.Slot), d.Template, d.Before)
		} else {
			changed, err = tx.ExecContext(ctx, `UPDATE stackable_items SET quantity=? WHERE character_id=? AND slot=? AND template=? AND quantity=?`,
				d.After, c.CharacterID, int(d.Slot), d.Template, d.Before)
		}
		if err != nil {
			return out, err
		}
		if affected, rowsErr := changed.RowsAffected(); rowsErr != nil {
			return out, rowsErr
		} else if affected != 1 {
			return out, fmt.Errorf("equipment upgrade consumable slot %d changed before commit", d.Slot)
		}
	}

	if c.GoldCost > 0 {
		var gold uint32
		err = tx.QueryRowContext(ctx, `SELECT gold FROM wallets WHERE character_id=?`, c.CharacterID).Scan(&gold)
		if err == sql.ErrNoRows {
			return out, fmt.Errorf("equipment upgrade wallet missing before commit")
		}
		if err != nil {
			return out, err
		}
		if gold != c.GoldBefore {
			return out, fmt.Errorf("equipment upgrade wallet changed before commit: got %d want %d", gold, c.GoldBefore)
		}
		if gold < c.GoldCost {
			return out, fmt.Errorf("equipment upgrade insufficient gold: have %d cost %d", gold, c.GoldCost)
		}
		changed, execErr := tx.ExecContext(ctx, `UPDATE wallets SET gold=? WHERE character_id=? AND gold=?`, gold-c.GoldCost, c.CharacterID, c.GoldBefore)
		if execErr != nil {
			return out, execErr
		}
		if affected, rowsErr := changed.RowsAffected(); rowsErr != nil {
			return out, rowsErr
		} else if affected != 1 {
			return out, fmt.Errorf("equipment upgrade wallet changed before commit")
		}
	}

	changed, execErr := tx.ExecContext(ctx, `UPDATE items SET template=? WHERE id=? AND character_id=? AND space=? AND slot=? AND template=?`,
		c.ResultTemplate, c.TargetItemID, c.CharacterID, int(c.TargetSpace), int(c.TargetSlot), c.TargetTemplate)
	if execErr != nil {
		return out, execErr
	}
	if affected, rowsErr := changed.RowsAffected(); rowsErr != nil {
		return out, rowsErr
	} else if affected != 1 {
		return out, fmt.Errorf("equipment upgrade target changed before commit")
	}
	if c.ClearRandomOptions {
		if _, err = tx.ExecContext(ctx, `DELETE FROM item_random_options WHERE item_id=?`, c.TargetItemID); err != nil {
			return out, err
		}
	}

	now := time.Now().UTC().Format(time.RFC3339Nano)
	if _, err = tx.ExecContext(ctx, `INSERT INTO item_growth(item_id,character_id,state,updated_at) VALUES(?,?,?,?)
		ON CONFLICT(item_id) DO UPDATE SET character_id=excluded.character_id,state=excluded.state,updated_at=excluded.updated_at`,
		c.TargetItemID, c.CharacterID, c.TargetAfter, now); err != nil {
		return out, err
	}
	if _, err = tx.ExecContext(ctx, `INSERT INTO item_use_replay(character_id,operation_key,request_hash,response,created_at) VALUES(?,?,?,?,?)`,
		c.CharacterID, c.OperationKey, c.RequestHash, c.Response, now); err != nil {
		return out, err
	}
	if err = tx.Commit(); err != nil {
		return out, err
	}
	return EquipmentUpgradeResult{Response: append([]byte(nil), c.Response...)}, nil
}
