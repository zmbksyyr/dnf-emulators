package characters

import (
	"context"
	"dnflocal/internal/catalog"
	"testing"
)

// TestStackLimitZeroCharactersPathsUseOldDefault checks the old 1.1.0 runtime
// fallback (config +0x53C = 1,000,000) at the Go inventory entry points when a
// stackable definition carries StackLimit 0. Full stacks must still reject
// overflow/merge instead of being treated as unlimited.
func TestStackLimitZeroCharactersPathsUseOldDefault(t *testing.T) {
	ctx := context.Background()
	s, err := Open(":memory:", Policy{InitialFatigue: 156, InitialVaultSlots: 4})
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	if err = s.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	r, err := s.Create(ctx, "DefaultCap", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	if _, _, err = s.Vault(ctx, r.ID); err != nil {
		t.Fatal(err)
	}
	const template uint32 = 1106
	g := catalog.Gameplay{Items: map[uint32]catalog.Item{
		template: {ID: template, Kind: "[waste]", Stackable: true},
	}}

	// Bag merge: a zero StackLimit definition resolves to 1,000,000, so a
	// full destination stack refuses one more item.
	if _, err = s.db.ExecContext(ctx,
		"INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(?,?,?,?),(?,?,?,?)",
		r.ID, 65, template, catalog.DefaultStackLimit, r.ID, 66, template, 1); err != nil {
		t.Fatal(err)
	}
	if _, err = s.MoveBagSlots(ctx, r.ID, 66, 65, template, template, 1, g); err == nil {
		t.Fatal("bag merge past default stack limit accepted")
	}
	var bagQty uint32
	if err = s.db.QueryRowContext(ctx,
		"SELECT quantity FROM stackable_items WHERE character_id=? AND slot=66 AND template=?",
		r.ID, template).Scan(&bagQty); err != nil || bagQty != 1 {
		t.Fatalf("bag source changed after rejected merge qty=%d err=%v", bagQty, err)
	}

	// Vault merge: same zero-limit fallback on the vault destination.
	if _, err = s.db.ExecContext(ctx,
		"INSERT INTO vault_stackables(character_id,slot,template,quantity) VALUES(?,?,?,?)",
		r.ID, 1, template, catalog.DefaultStackLimit); err != nil {
		t.Fatal(err)
	}
	lookup := func(id uint32) (catalog.Item, bool) {
		v, ok := g.Items[id]
		return v, ok
	}
	if _, err = s.MoveVaultSlot(ctx, r.ID,
		VaultEndpoint{Space: 0, Slot: 66, Template: template},
		VaultEndpoint{Space: VaultSpace, Slot: 1, Template: template},
		1, lookup); err == nil {
		t.Fatal("vault merge past default stack limit accepted")
	}
	var vaultQty uint32
	if err = s.db.QueryRowContext(ctx,
		"SELECT quantity FROM vault_stackables WHERE character_id=? AND slot=1 AND template=?",
		r.ID, template).Scan(&vaultQty); err != nil || vaultQty != catalog.DefaultStackLimit {
		t.Fatalf("vault destination changed after rejected merge qty=%d err=%v", vaultQty, err)
	}

	// PlaceStackable also resolves zero to the default: >1,000,000 rejects
	// atomically, while exactly 1,000,000 is accepted.
	tx, err := s.db.BeginTx(ctx, nil)
	if err != nil {
		t.Fatal(err)
	}
	if _, err = placeStackable(ctx, tx, r.ID, 2206, catalog.DefaultStackLimit+1, 0, 67, 67, map[uint32]bool{}); err == nil {
		t.Fatal("placeStackable accepted quantity above default stack limit")
	}
	_ = tx.Rollback()
	tx, err = s.db.BeginTx(ctx, nil)
	if err != nil {
		t.Fatal(err)
	}
	if _, err = placeStackable(ctx, tx, r.ID, 2206, catalog.DefaultStackLimit, 0, 67, 67, map[uint32]bool{}); err != nil {
		t.Fatal(err)
	}
	if err = tx.Commit(); err != nil {
		t.Fatal(err)
	}
	if err = s.db.QueryRowContext(ctx,
		"SELECT quantity FROM stackable_items WHERE character_id=? AND slot=67 AND template=2206",
		r.ID).Scan(&bagQty); err != nil || bagQty != catalog.DefaultStackLimit {
		t.Fatalf("placeStackable default stack qty=%d err=%v", bagQty, err)
	}
}
