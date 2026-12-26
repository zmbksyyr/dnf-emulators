package characters

import (
	"context"
	"dnflocal/internal/catalog"
	"os"
	"path/filepath"
	"testing"
)

// a01TestDBPath returns a scratch DB path whose whole directory is removed by
// t.Cleanup after Store.Close. It avoids Go's t.TempDir cleanup failing on
// SQLite WAL sidecar files left by this Windows modernc build.
func a01TestDBPath(t *testing.T, name string) string {
	t.Helper()
	dir, err := os.MkdirTemp("", "a01-characters-")
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = os.RemoveAll(dir) })
	return filepath.Join(dir, name)
}

func TestGoldPickupOverflowRollsBackReceiptAndWallet(t *testing.T) {
	ctx := context.Background()
	// The repository's sqlite build on this Windows host does not commit the
	// default rollback journal; an in-memory single-connection store keeps the
	// same transactional SQL semantics for this rollback test without touching
	// the production Open path.
	s, err := Open(":memory:", Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	if err = s.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	if err = s.OpenQuests(ctx); err != nil {
		t.Fatal(err)
	}
	if err = s.EnsureCeraWallet(ctx); err != nil {
		t.Fatal(err)
	}
	r, err := s.Create(ctx, "GoldOverflow", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	if _, err = s.CollectGold(ctx, r.ID, "seed", 1); err != nil {
		t.Fatal(err)
	}
	if _, err = s.db.ExecContext(ctx, "UPDATE wallets SET gold=? WHERE character_id=?", uint64(4294967295), r.ID); err != nil {
		t.Fatal(err)
	}
	if _, err = s.CollectGold(ctx, r.ID, "overflow-drop", 1); err == nil {
		t.Fatal("overflowing gold pickup accepted")
	}
	var balance uint64
	if err = s.db.QueryRowContext(ctx, "SELECT gold FROM wallets WHERE character_id=?", r.ID).Scan(&balance); err != nil {
		t.Fatal(err)
	}
	if balance != 4294967295 {
		t.Fatalf("wallet changed after failed pickup: %d", balance)
	}
	var count int
	if err = s.db.QueryRowContext(ctx, "SELECT COUNT(*) FROM gold_pickups WHERE origin='overflow-drop'").Scan(&count); err != nil {
		t.Fatal(err)
	}
	if count != 0 {
		t.Fatalf("failed pickup receipt persisted: %d", count)
	}
}

func TestClearCardGoldSourceMismatchDoesNotOverwriteFrozenPlan(t *testing.T) {
	ctx := context.Background()
	s, err := Open(":memory:", Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	if err = s.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	if err = s.OpenQuests(ctx); err != nil {
		t.Fatal(err)
	}
	r, err := s.Create(ctx, "CardSource", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	first, err := s.FreezeClearCardGold(ctx, r.ID, "run-x", "source-a", 47)
	if err != nil || first != 47 {
		t.Fatal(first, err)
	}
	if _, err = s.FreezeClearCardGold(ctx, r.ID, "run-x", "source-b", 49); err == nil {
		t.Fatal("mismatched source overwrite accepted")
	}
	again, err := s.FreezeClearCardGold(ctx, r.ID, "run-x", "source-a", 49)
	if err != nil || again != 47 {
		t.Fatal(again, err)
	}
}

func TestZeroStackLimitPickupUsesOldDefaultAndStopsAtFullStack(t *testing.T) {
	ctx := context.Background()
	s, err := Open(":memory:", Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	if err = s.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	if err = s.OpenQuests(ctx); err != nil {
		t.Fatal(err)
	}
	r, err := s.Create(ctx, "DefaultLimitBoundary", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	const template uint32 = 6001
	const slot uint16 = 65
	if _, err = s.db.ExecContext(ctx,
		"INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(?,?,?,?)",
		r.ID, slot, template, catalog.DefaultStackLimit-1); err != nil {
		t.Fatal(err)
	}
	first, err := s.CollectStackable(ctx, r.ID, "pickup:run-a01:6001:fill", template, 0, [2]uint16{slot, slot})
	if err != nil || first.Slot != slot || first.Quantity != catalog.DefaultStackLimit {
		t.Fatalf("default-limit fill item=%+v err=%v", first, err)
	}
	if _, err = s.CollectStackable(ctx, r.ID, "pickup:run-a01:6001:overflow", template, 0, [2]uint16{slot, slot}); err == nil {
		t.Fatal("full default-limit stack accepted an extra pickup")
	}
	var receipts, rows, quantity int
	if err = s.db.QueryRowContext(ctx, "SELECT COUNT(*) FROM stackable_pickups WHERE character_id=?", r.ID).Scan(&receipts); err != nil {
		t.Fatal(err)
	}
	if err = s.db.QueryRowContext(ctx, "SELECT COUNT(*), COALESCE(MAX(quantity),0) FROM stackable_items WHERE character_id=? AND template=?", r.ID, template).Scan(&rows, &quantity); err != nil {
		t.Fatal(err)
	}
	if receipts != 1 || rows != 1 || uint32(quantity) != catalog.DefaultStackLimit {
		t.Fatalf("full-limit rollback receipts=%d rows=%d quantity=%d", receipts, rows, quantity)
	}
}
