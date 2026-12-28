package database

import (
	"context"
	"dfolan/internal/database/sqlcgen"
	"dfolan/internal/inventory"
	"fmt"
)

// WithShopVaults runs inside CommitAccountMaterialEventTx: account, character
// and shared material counts are already locked. No save can commit separately
// from payment, purchased items, limit counters and the enclosing event.
func (tx *Tx) WithShopVaults(ctx context.Context, apply func(inventory.ShopVaults) (inventory.ShopVaults, error)) error {
	options, err := tx.queries.CharacterUnifiedOptions(ctx, tx.characterID)
	if err != nil {
		return err
	}
	var vaults inventory.ShopVaults
	for _, option := range options {
		// Native 145ad9bc0 checks option 0x98 == 1. Missing/disabled settings
		// must not authorize spending saved warehouse items.
		if option.OptIndex == 152 {
			vaults.Enabled = option.Value == 1
		}
	}
	if !vaults.Enabled {
		_, err = apply(vaults)
		return err
	}
	var present [2]bool
	for i := range vaults.Personal {
		vaults.Personal[i], err = lockPersonalVault(ctx, tx.queries, tx.characterID, i == 1)
		if err != nil && !isNoRows(err) {
			return err
		}
		present[i] = err == nil
	}
	if err = tx.queries.EnsureAccountVault(ctx, tx.accountID); err != nil {
		return err
	}
	vaults.Shared, err = lockSharedVault(ctx, tx.queries, tx.accountID)
	if err != nil {
		return err
	}
	next, err := apply(vaults)
	if err != nil {
		return err
	}
	for i := range next.Personal {
		if next.Personal[i].Slots != vaults.Personal[i].Slots || next.Personal[i].ConfigVersion != vaults.Personal[i].ConfigVersion {
			return fmt.Errorf("shop changed personal vault identity")
		}
		if present[i] {
			if err = savePersonalVaultItems(ctx, tx.queries, tx.characterID, next.Personal[i].Items, i == 1); err != nil {
				return err
			}
		}
	}
	if next.Shared.Slots != vaults.Shared.Slots {
		return fmt.Errorf("shop changed shared vault capacity")
	}
	return tx.queries.SaveAccountVault(ctx, sqlcgen.SaveAccountVaultParams{AccountID: tx.accountID, Slots: int32(next.Shared.Slots), Gold: int64(next.Shared.Gold), Items: next.Shared.Items})
}
