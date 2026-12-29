package characters

import (
	"context"
	"encoding/binary"
	"fmt"
)

func DeleteRequest(b []byte) (uint16, string, error) {
	if len(b) < 6 {
		return 0, "", fmt.Errorf("short delete request")
	}
	name, n, e := NameRequest(b[2:])
	if e != nil {
		return 0, "", e
	}
	for _, v := range b[2+n:] {
		if v != 0 {
			return 0, "", fmt.Errorf("unknown delete flags")
		}
	}
	return binary.LittleEndian.Uint16(b), name, nil
}

// Archive ownership instead of cascading destructive deletes. The roster slot
// and name become reusable while the exact character and associated progress
// remain recoverable locally. Only a current owned slot/name pair can match.
func (s *Store) Delete(ctx context.Context, slot uint16, name string) error {
	rows, e := s.List(ctx)
	if e != nil {
		return e
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return e
	}
	defer tx.Rollback()
	var id int64
	if e = tx.QueryRowContext(ctx, "SELECT id FROM characters WHERE account=? AND slot=? AND name=?", "local-stage1", slot, name).Scan(&id); e != nil {
		return e
	}
	_, e = tx.ExecContext(ctx, "UPDATE characters SET account=?,name_key=? WHERE id=?", fmt.Sprintf("deleted:%d", id), fmt.Sprintf("deleted:%d", id), id)
	if e != nil {
		return e
	}
	remaining := make([]Role, 0, len(rows))
	for _, r := range rows {
		if r.ID != id {
			remaining = append(remaining, r)
		}
	}
	if e = writeLayout(ctx, tx, layoutRows(remaining)); e != nil {
		return e
	}
	return tx.Commit()
}

// CN14569ba50 success consumes flag8 then slot16 after dispatcher status.
func DeleteSuccess(slot uint16) []byte { return binary.LittleEndian.AppendUint16([]byte{1, 0}, slot) }
