package characters

import (
	"context"
	"database/sql"
	"fmt"
	"strings"
)

// Account Cera is authoritative only after explicit migration or a genuinely
// fresh account seed. Legacy per-role balances are retained as evidence.
func (s *Store) OpenAccountCera(ctx context.Context) error {
	_, e := s.db.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS account_cera_v109(account TEXT PRIMARY KEY,balance INTEGER NOT NULL CHECK(balance>=0 AND balance<=2147483647),source_role INTEGER NOT NULL,legacy_balance INTEGER NOT NULL)`)
	return e
}
func accountForCera(ctx context.Context, tx *sql.Tx, role int64) (string, error) {
	var account string
	e := tx.QueryRowContext(ctx, "SELECT account FROM characters WHERE id=?", role).Scan(&account)
	if e != nil {
		return "", e
	}
	if account == "" || strings.HasPrefix(account, "deleted:") {
		return "", fmt.Errorf("inactive Cera owner")
	}
	return account, nil
}

// MigrateAccountCera preserves a caller-confirmed role balance, not a sum,
// min, max or reset. The expected balance guards against concurrent spending.
func (s *Store) MigrateAccountCera(ctx context.Context, role int64, expected uint32) error {
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return e
	}
	defer tx.Rollback()
	account, e := accountForCera(ctx, tx, role)
	if e != nil {
		return e
	}
	var balance, seeded uint32
	if e = tx.QueryRowContext(ctx, "SELECT cera,cera_seeded FROM wallets WHERE character_id=?", role).Scan(&balance, &seeded); e != nil {
		return e
	}
	if seeded != 1 || balance != expected {
		return fmt.Errorf("Cera migration balance changed or unseeded")
	}
	var owner int64
	var original uint32
	e = tx.QueryRowContext(ctx, "SELECT source_role,legacy_balance FROM account_cera_v109 WHERE account=?", account).Scan(&owner, &original)
	if e == nil {
		if owner != role || original != expected {
			return fmt.Errorf("Cera already migrated from another choice")
		}
		return tx.Commit()
	}
	if e != sql.ErrNoRows {
		return e
	}
	if _, e = tx.ExecContext(ctx, "INSERT INTO account_cera_v109 VALUES(?,?,?,?)", account, balance, role, balance); e != nil {
		return e
	}
	return tx.Commit()
}
func (s *Store) accountCera(ctx context.Context, role int64, initial uint32) (uint32, error) {
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return 0, e
	}
	defer tx.Rollback()
	account, e := accountForCera(ctx, tx, role)
	if e != nil {
		return 0, e
	}
	var balance uint32
	e = tx.QueryRowContext(ctx, "SELECT balance FROM account_cera_v109 WHERE account=?", account).Scan(&balance)
	if e == nil {
		return balance, tx.Commit()
	}
	if e != sql.ErrNoRows {
		return 0, e
	}
	var legacy int
	e = tx.QueryRowContext(ctx, "SELECT count(*) FROM wallets w JOIN characters c ON c.id=w.character_id WHERE c.account=? AND w.cera_seeded=1", account).Scan(&legacy)
	if e != nil {
		return 0, e
	}
	if legacy > 0 {
		return 0, fmt.Errorf("account Cera migration requires an explicit legacy balance choice")
	}
	_, e = tx.ExecContext(ctx, "INSERT INTO account_cera_v109 VALUES(?,?,0,0)", account, initial)
	if e != nil {
		return 0, e
	}
	return initial, tx.Commit()
}
func (s *Store) AccountCeraReady(ctx context.Context, role int64) (bool, error) {
	var n int
	e := s.db.QueryRowContext(ctx, "SELECT count(*) FROM account_cera_v109 a JOIN characters c ON c.account=a.account WHERE c.id=?", role).Scan(&n)
	return n == 1, e
}

func (s *Store) ValidateAccountCeraMigration(ctx context.Context) error {
	var n int
	e := s.db.QueryRowContext(ctx, `SELECT count(DISTINCT c.account) FROM characters c JOIN wallets w ON w.character_id=c.id LEFT JOIN account_cera_v109 a ON a.account=c.account WHERE c.account NOT LIKE 'deleted:%' AND w.cera_seeded=1 AND a.account IS NULL`).Scan(&n)
	if e != nil {
		return e
	}
	if n != 0 {
		return fmt.Errorf("%d accounts need an explicit legacy Cera migration before startup", n)
	}
	return nil
}
