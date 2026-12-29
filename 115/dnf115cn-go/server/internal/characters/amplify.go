package characters

import (
	"bytes"
	"context"
	"database/sql"
	"encoding/binary"
	"fmt"
	"time"
)

// EnhanceCommit is one first-time amplification result to persist. All fields
// are validated inside a single transaction so the book deduction, 212-byte
// equipment state and replay record either all land or none do.
type EnhanceCommit struct {
	CharacterID    int64
	OperationKey   string
	RequestHash    []byte // SHA-256 of the decoded 32-byte request
	TargetItemID   int64
	TargetTemplate uint32
	TargetSpace    byte
	TargetSlot     uint16
	TargetBefore   []byte // 212-byte state observed by the handler
	TargetAfter    []byte // 212-byte state after amplification
	SourceSlot     uint16
	SourceTemplate uint32
	SourceBefore   uint32
	SourceAfter    uint32
	Response       []byte // 32-byte success response to replay
}

// EnhanceResult reports whether the commit found an already-stored replay
// record instead of applying the changes again.
type EnhanceResult struct {
	Replayed bool
	Response []byte
}

// LookupItemUseReplay returns a previously stored response for key. A key hit
// with a different request hash is an error: the client must not reuse a
// packet operation key for a different request.
func (s *Store) LookupItemUseReplay(ctx context.Context, characterID int64, operationKey string, requestHash []byte) ([]byte, bool, error) {
	if characterID <= 0 || operationKey == "" || len(requestHash) != 32 {
		return nil, false, fmt.Errorf("invalid item use replay lookup")
	}
	var storedHash, response []byte
	e := s.db.QueryRowContext(ctx, `SELECT request_hash,response FROM item_use_replay WHERE character_id=? AND operation_key=?`, characterID, operationKey).Scan(&storedHash, &response)
	if e == sql.ErrNoRows {
		return nil, false, nil
	}
	if e != nil {
		return nil, false, e
	}
	if !bytes.Equal(storedHash, requestHash) {
		return nil, false, fmt.Errorf("item use operation key already belongs to a different request")
	}
	return append([]byte(nil), response...), true, nil
}

// CommitEnhanceOnce applies one op205 success atomically:
//   - existing replay key with same hash -> return stored response, no writes
//   - existing replay key with different hash -> reject
//   - otherwise compare observed target state/book row, deduct the book, upsert
//     item_growth and insert item_use_replay in the same transaction.
func (s *Store) CommitEnhanceOnce(ctx context.Context, c EnhanceCommit) (EnhanceResult, error) {
	var out EnhanceResult
	if c.CharacterID <= 0 || c.OperationKey == "" || len(c.RequestHash) != 32 {
		return out, fmt.Errorf("invalid enhance commit identity")
	}
	if c.TargetItemID <= 0 || c.TargetTemplate == 0 || c.TargetSlot > 0x7fff {
		return out, fmt.Errorf("invalid enhance commit target")
	}
	if c.SourceSlot == 0 || c.SourceTemplate == 0 || c.SourceBefore == 0 || c.SourceAfter >= c.SourceBefore {
		return out, fmt.Errorf("invalid enhance commit source")
	}
	if len(c.TargetBefore) != 212 || len(c.TargetAfter) != 212 {
		return out, fmt.Errorf("enhance commit state must be 212 bytes")
	}
	if binary.LittleEndian.Uint32(c.TargetBefore[2:6]) != c.TargetTemplate ||
		binary.LittleEndian.Uint32(c.TargetAfter[2:6]) != c.TargetTemplate {
		return out, fmt.Errorf("enhance commit state template mismatch")
	}
	if len(c.Response) != 32 {
		return out, fmt.Errorf("enhance commit response must be 32 bytes")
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
		return EnhanceResult{Replayed: true, Response: append([]byte(nil), storedResponse...)}, nil
	}
	if e != sql.ErrNoRows {
		return out, e
	}

	var targetTemplate uint32
	var targetDurability uint16
	e = tx.QueryRowContext(ctx, `SELECT template,durability FROM items WHERE id=? AND character_id=? AND space=? AND slot=?`,
		c.TargetItemID, c.CharacterID, int(c.TargetSpace), int(c.TargetSlot)).Scan(&targetTemplate, &targetDurability)
	if e == sql.ErrNoRows {
		return out, fmt.Errorf("equipment target missing or moved before enhancement commit")
	}
	if e != nil {
		return out, e
	}
	if targetTemplate != c.TargetTemplate {
		return out, fmt.Errorf("equipment target template changed before enhancement commit")
	}

	var existingState []byte
	e = tx.QueryRowContext(ctx, `SELECT state FROM item_growth WHERE item_id=? AND character_id=?`, c.TargetItemID, c.CharacterID).Scan(&existingState)
	if e == nil {
		// item_growth is keyed by the stable items.id, while the 212-byte
		// row carries the live slot. A moved item can therefore have a stale
		// slot in its stored blob; compare after overlaying the live identity
		// columns so growth fields are still checked byte-for-byte.
		if len(existingState) == 212 {
			normalized := append([]byte(nil), existingState...)
			binary.LittleEndian.PutUint16(normalized[0:2], c.TargetSlot)
			binary.LittleEndian.PutUint32(normalized[2:6], c.TargetTemplate)
			binary.LittleEndian.PutUint16(normalized[11:13], targetDurability)
			binary.LittleEndian.PutUint32(normalized[6:10], 0)
			existingState = normalized
		}
		if len(existingState) != 212 || !bytes.Equal(existingState, c.TargetBefore) {
			return out, fmt.Errorf("equipment state changed before enhancement commit")
		}
	} else if e == sql.ErrNoRows {
		if targetStateHasGrowth(c.TargetBefore) {
			return out, fmt.Errorf("equipment state has unstored growth fields before enhancement commit")
		}
	} else {
		return out, e
	}

	var sourceTemplate uint32
	var sourceQuantity uint32
	e = tx.QueryRowContext(ctx, `SELECT template,quantity FROM stackable_items WHERE character_id=? AND slot=?`,
		c.CharacterID, int(c.SourceSlot)).Scan(&sourceTemplate, &sourceQuantity)
	if e == sql.ErrNoRows {
		return out, fmt.Errorf("enhancement consumable missing before enhancement commit")
	}
	if e != nil {
		return out, e
	}
	if sourceTemplate != c.SourceTemplate || sourceQuantity != c.SourceBefore {
		return out, fmt.Errorf("enhancement consumable changed before enhancement commit")
	}

	var changed sql.Result
	if c.SourceAfter == 0 {
		changed, e = tx.ExecContext(ctx, `DELETE FROM stackable_items WHERE character_id=? AND slot=? AND template=? AND quantity=?`,
			c.CharacterID, int(c.SourceSlot), c.SourceTemplate, c.SourceBefore)
	} else {
		changed, e = tx.ExecContext(ctx, `UPDATE stackable_items SET quantity=? WHERE character_id=? AND slot=? AND template=? AND quantity=?`,
			c.SourceAfter, c.CharacterID, int(c.SourceSlot), c.SourceTemplate, c.SourceBefore)
	}
	if e != nil {
		return out, e
	}
	if affected, e := changed.RowsAffected(); e != nil {
		return out, e
	} else if affected != 1 {
		return out, fmt.Errorf("enhancement consumable changed before enhancement commit")
	}

	now := time.Now().UTC().Format(time.RFC3339Nano)
	if _, e = tx.ExecContext(ctx, `INSERT INTO item_growth(item_id,character_id,state,updated_at) VALUES(?,?,?,?)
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
	return EnhanceResult{Response: append([]byte(nil), c.Response...)}, nil
}

func targetStateHasGrowth(state []byte) bool {
	if len(state) != 212 {
		return true
	}
	return state[10]&0x1f != 0 ||
		binary.LittleEndian.Uint32(state[14:18]) != 0 ||
		state[18] != 0 ||
		state[19] != 0 ||
		binary.LittleEndian.Uint16(state[20:22]) != 0
}
