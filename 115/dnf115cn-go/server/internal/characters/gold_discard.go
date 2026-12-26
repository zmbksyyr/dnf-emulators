package characters

import (
	"context"
	"fmt"
)

// DiscardGold atomically debits a wallet once for one server-owned scene
// object. Replaying the same origin returns the already committed balance.
func (s *Store) DiscardGold(ctx context.Context, role int64, origin string, amount uint32) (uint32, error) {
	if role <= 0 || origin == "" || amount == 0 {
		return 0, fmt.Errorf("invalid gold discard")
	}
	if _, err := s.db.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS gold_discards(origin TEXT PRIMARY KEY,character_id INTEGER NOT NULL,amount INTEGER NOT NULL)`); err != nil {
		return 0, err
	}
	tx, err := s.db.BeginTx(ctx, nil)
	if err != nil {
		return 0, err
	}
	defer tx.Rollback()
	result, err := tx.ExecContext(ctx, "INSERT OR IGNORE INTO gold_discards VALUES(?,?,?)", origin, role, amount)
	if err != nil {
		return 0, err
	}
	inserted, err := result.RowsAffected()
	if err != nil {
		return 0, err
	}
	var owner int64
	var recorded uint32
	if err = tx.QueryRowContext(ctx, "SELECT character_id,amount FROM gold_discards WHERE origin=?", origin).Scan(&owner, &recorded); err != nil {
		return 0, err
	}
	if owner != role || recorded != amount {
		return 0, fmt.Errorf("gold discard receipt mismatch")
	}
	if inserted == 1 {
		result, err = tx.ExecContext(ctx, "UPDATE wallets SET gold=gold-? WHERE character_id=? AND gold>=?", amount, role, amount)
		if err != nil {
			return 0, err
		}
		changed, err := result.RowsAffected()
		if err != nil {
			return 0, err
		}
		if changed != 1 {
			return 0, fmt.Errorf("insufficient gold")
		}
	}
	var balance uint64
	if err = tx.QueryRowContext(ctx, "SELECT gold FROM wallets WHERE character_id=?", role).Scan(&balance); err != nil {
		return 0, err
	}
	if balance > uint64(^uint32(0)) {
		return 0, fmt.Errorf("wallet overflow")
	}
	return uint32(balance), tx.Commit()
}
