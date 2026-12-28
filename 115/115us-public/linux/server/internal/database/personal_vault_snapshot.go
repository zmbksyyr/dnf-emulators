package database

import "context"

// PersonalVaults reads both character-owned vaults in one transaction after
// verifying ownership. It does not create rows or include the account vault.
func (s *Store) PersonalVaults(ctx context.Context, account, id int64) ([2]VaultState, error) {
	var out [2]VaultState
	tx, err := s.engine.begin(ctx)
	if err != nil {
		return out, err
	}
	defer tx.rollback(ctx)
	if _, err = lockCharacter(ctx, tx, account, id); err != nil {
		return out, err
	}
	for i := range out {
		out[i], err = lockPersonalVault(ctx, tx.queries(), id, i == 1)
		if err != nil && !isNoRows(err) {
			return out, err
		}
	}
	return out, tx.commit(ctx)
}
