package workflow

import (
	"context"
	"dfolan/internal/database"
	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
	"encoding/json"
	"fmt"
)

func (s *ItemService) PrimerCollection(ctx context.Context, role database.Character, action inventory.PrimerCollectionAction) (database.Character, bool, error) {
	sequence, err := s.Items.PrimerCollectionSequence(InventoryRole(role))
	if err != nil {
		return role, false, err
	}
	opcode := protocol.PrimerExchangeOpcode
	if action.Template != 0 {
		opcode = protocol.PrimerCraftOpcode
	}
	// Account-vault events are account-scoped: include character ID, persisted
	// sequence AND action, so another character cannot replay this operation.
	key := fmt.Sprintf("primer-collection:%d:%d:%d:%d:%d:%d:%d:%d", role.ID, sequence, opcode, action.Option, action.Template, action.From, action.To, action.Batches)
	saved, _, _, applied, err := s.Store.CommitAccountVault(ctx, role.AccountID, role.ID, s.Items.Catalog.Source.SaveIdentity(), key, opcode,
		func(current database.Character, materials json.RawMessage, vault database.AccountVaultState) (json.RawMessage, json.RawMessage, database.AccountVaultState, error) {
			return s.Items.PreparePrimerCollection(InventoryRole(current), materials, vault, action, sequence)
		})
	if err != nil {
		return role, false, err
	}
	saved.WireID = role.WireID
	// Replay uses the returned authoritative state; no transient receipt is
	// needed to reconstruct either the snapshot or the native one-byte ACK.
	return saved, applied, nil
}
