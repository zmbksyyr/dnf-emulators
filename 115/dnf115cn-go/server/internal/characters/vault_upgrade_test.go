package characters

import (
	"context"
	"testing"
)

func TestVaultUpgradeStagesAndRefusal(t *testing.T) {
	ctx := context.Background()
	s, r := openVaultStore(t, 8)
	if _, e := s.db.Exec(`INSERT INTO stackable_items VALUES(?,66,2660237,17),(?,67,50,1),(?,68,2660296,1)`, r.ID, r.ID, r.ID); e != nil {
		t.Fatal(e)
	}
	if _, _, e := s.UpgradeVault(ctx, r.ID, 68); e == nil {
		t.Fatal("wrong ticket accepted")
	}
	item, n, e := s.UpgradeVault(ctx, r.ID, 67)
	if e != nil || n != 24 || item.Quantity != 0 {
		t.Fatalf("%+v %d %v", item, n, e)
	}
	for _, want := range vaultCapacities55[2:] {
		_, n, e = s.UpgradeVault(ctx, r.ID, 66)
		if e != nil || n != want {
			t.Fatalf("want %d got %d %v", want, n, e)
		}
	}
	if _, _, e = s.UpgradeVault(ctx, r.ID, 66); e == nil {
		t.Fatal("max accepted")
	}
	var q int
	if e = s.db.QueryRow(`SELECT quantity FROM stackable_items WHERE character_id=? AND slot=66`, r.ID).Scan(&q); e != nil || q != 2 {
		t.Fatalf("remaining %d %v", q, e)
	}
	capacity, _, e := s.Vault(ctx, r.ID)
	if e != nil || capacity != 264 {
		t.Fatalf("saved %d %v", capacity, e)
	}
}

func TestVaultUpgradeRollsBackTicketOnStorageFailure(t *testing.T) {
	ctx := context.Background()
	s, r := openVaultStore(t, 8)
	if _, _, e := s.Vault(ctx, r.ID); e != nil {
		t.Fatal(e)
	}
	if _, e := s.db.Exec(`INSERT INTO stackable_items VALUES(?,66,2660237,1); CREATE TRIGGER fail_upgrade BEFORE UPDATE ON character_vaults BEGIN SELECT RAISE(ABORT,'injected failure'); END`, r.ID); e != nil {
		t.Fatal(e)
	}
	if _, _, e := s.UpgradeVault(ctx, r.ID, 66); e == nil {
		t.Fatal("failure ignored")
	}
	var q int
	if e := s.db.QueryRow(`SELECT quantity FROM stackable_items WHERE character_id=? AND slot=66`, r.ID).Scan(&q); e != nil || q != 1 {
		t.Fatalf("ticket lost %d %v", q, e)
	}
	n, _, e := s.Vault(ctx, r.ID)
	if e != nil || n != 8 {
		t.Fatalf("capacity mutated %d %v", n, e)
	}
}
