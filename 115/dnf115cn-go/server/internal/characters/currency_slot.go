package characters

import (
	"context"
	"database/sql"
)

// Slot2 is the distinct inventory currency owner selected by exact55
// 145f62f20 (table+0x10). Preserve stored quantity, never substitute gold.
func (s *Store) SecondaryCurrency(ctx context.Context, role int64) (uint32, error) {
	var amount uint32
	e := s.db.QueryRowContext(ctx, "SELECT quantity FROM stackable_items WHERE character_id=? AND slot=2", role).Scan(&amount)
	if e == sql.ErrNoRows {
		return 0, nil
	}
	return amount, e
}

// Read only the established wallet. NPC purchases must not initialize Cera
// or replace a real balance with the configured starting amount.
func (s *Store) StoredCera(ctx context.Context, role int64) (uint32, error) {
	var amount uint32
	if s.legacyCera {
		e := s.db.QueryRowContext(ctx, "SELECT cera FROM wallets WHERE character_id=? AND cera_seeded=1", role).Scan(&amount)
		return amount, e
	}
	e := s.db.QueryRowContext(ctx, "SELECT a.balance FROM account_cera_v109 a JOIN characters c ON c.account=a.account WHERE c.id=? AND c.account NOT LIKE 'deleted:%'", role).Scan(&amount)
	return amount, e
}
