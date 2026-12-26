package characters

import (
	"context"
	"database/sql"
	"fmt"
)

// Explicit launch compatibility mode while the owner of conflicting legacy
// balances has not chosen which balance to migrate. Never used as an error fallback.
func (s *Store) EnableLegacyCera(ctx context.Context) error {
	var n int
	if e := s.db.QueryRowContext(ctx, `SELECT count(*) FROM account_cera_v109`).Scan(&n); e != nil {
		return e
	}
	if n != 0 {
		return fmt.Errorf("cannot revert an initialized account wallet")
	}
	s.legacyCera = true
	return nil
}
func (s *Store) ceraOwner(ctx context.Context, tx *sql.Tx, role int64) (any, error) {
	a, e := accountForCera(ctx, tx, role)
	if e != nil {
		return nil, e
	}
	if s.legacyCera {
		return role, nil
	}
	return a, nil
}
func (s *Store) ceraReadSQL() string {
	if s.legacyCera {
		return `SELECT cera FROM wallets WHERE character_id=? AND cera_seeded=1`
	}
	return `SELECT balance FROM account_cera_v109 WHERE account=?`
}
func (s *Store) ceraWriteSQL() string {
	if s.legacyCera {
		return `UPDATE wallets SET cera=? WHERE character_id=? AND cera_seeded=1`
	}
	return `UPDATE account_cera_v109 SET balance=? WHERE account=?`
}
func (s *Store) legacyRoleCera(ctx context.Context, role int64, initial uint32) (uint32, error) {
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return 0, e
	}
	defer tx.Rollback()
	if _, e = accountForCera(ctx, tx, role); e != nil {
		return 0, e
	}
	var cera, seeded uint32
	if e = tx.QueryRowContext(ctx, `SELECT cera,cera_seeded FROM wallets WHERE character_id=?`, role).Scan(&cera, &seeded); e != nil {
		return 0, e
	}
	if seeded == 0 {
		cera = initial
		if _, e = tx.ExecContext(ctx, `UPDATE wallets SET cera=?,cera_seeded=1 WHERE character_id=?`, cera, role); e != nil {
			return 0, e
		}
	}
	return cera, tx.Commit()
}
