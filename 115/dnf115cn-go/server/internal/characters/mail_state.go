package characters

import (
	"context"
	"fmt"
)

func (s *Store) ReadMails(ctx context.Context, role int64, ids []uint64) error {
	return s.ChangeTextMailState(ctx, role, ids, 2)
}

// state0 deletion is a retained tombstone, not a destructive SQL delete.
func (s *Store) ChangeTextMailState(ctx context.Context, role int64, ids []uint64, state uint16) error {
	if state != 0 && state != 2 {
		return fmt.Errorf("unsupported mail state")
	}
	if len(ids) == 0 {
		return fmt.Errorf("empty mail selection")
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return e
	}
	defer tx.Rollback()
	for _, id := range ids {
		if state == 0 {
			var n int
			if e = tx.QueryRowContext(ctx, "SELECT count(*) FROM mail_assets_v109 WHERE mail_id=? AND claimed=0", id).Scan(&n); e != nil {
				return e
			}
			if n != 0 {
				return fmt.Errorf("claim mail assets before deleting")
			}
		}
		r, e := tx.ExecContext(ctx, "UPDATE mail_text_v106 SET state=? WHERE id=? AND recipient_id=? AND (state IN (1,2) OR state=?)", state, id, role, state)
		if e != nil {
			return e
		}
		n, e := r.RowsAffected()
		if e != nil {
			return e
		}
		if n != 1 {
			return fmt.Errorf("mail not owned by recipient")
		}
	}
	return tx.Commit()
}
