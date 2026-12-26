package characters

import (
	"context"
	"path/filepath"
	"testing"
)

func TestAccountCeraSharedSpendAndMigrationChoice(t *testing.T) {
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), "account.sqlite")
	s, e := Open(path)
	if e != nil {
		t.Fatal(e)
	}
	defer func() { s.Close() }()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	if e = s.OpenQuests(ctx); e != nil {
		t.Fatal(e)
	}
	if e = s.EnsureCeraWallet(ctx); e != nil {
		t.Fatal(e)
	}
	a, e := s.Create(ctx, "First", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	b, e := s.Create(ctx, "Second", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	if _, e = s.db.Exec("INSERT INTO wallets(character_id,gold,cera,cera_seeded) VALUES(?,12,900,1),(?,34,700,1)", a.ID, b.ID); e != nil {
		t.Fatal(e)
	}
	if _, e = s.Cera(ctx, a.ID, 9999); e == nil {
		t.Fatal("conflicting legacy balances silently merged")
	}
	if e = s.MigrateAccountCera(ctx, b.ID, 701); e == nil {
		t.Fatal("stale migration choice accepted")
	}
	if e = s.MigrateAccountCera(ctx, b.ID, 700); e != nil {
		t.Fatal(e)
	}
	if value, e := s.Cera(ctx, a.ID, 9999); e != nil || value != 700 {
		t.Fatal(value, e)
	}
	if value, e := s.SpendCera(ctx, a.ID, 100); e != nil || value != 600 {
		t.Fatal(value, e)
	}
	if value, e := s.StoredCera(ctx, b.ID); e != nil || value != 600 {
		t.Fatal(value, e)
	}
	if e = s.MigrateAccountCera(ctx, b.ID, 700); e != nil {
		t.Fatal(e)
	}
	if value, _ := s.StoredCera(ctx, b.ID); value != 600 {
		t.Fatal("migration replay reset spent balance")
	}
	if _, _, e = s.PurchaseWithCera(ctx, b.ID, 700, "overdraw", ItemPlacement{Template: 1, Avatar: true}, 1); e == nil {
		t.Fatal("overdraft")
	}
	if value, _, e := s.PurchaseWithCera(ctx, b.ID, 50, "purchase", ItemPlacement{Template: 1, Avatar: true}, 1); e != nil || value != 550 {
		t.Fatal(value, e)
	}
	if e = s.Close(); e != nil {
		t.Fatal(e)
	}
	s, e = Open(path)
	if e != nil {
		t.Fatal(e)
	}
	if value, e := s.StoredCera(ctx, a.ID); e != nil || value != 550 {
		t.Fatal(value, e)
	}
	ga, _ := s.Gold(ctx, a.ID)
	gb, _ := s.Gold(ctx, b.ID)
	if ga != 12 || gb != 34 {
		t.Fatal("character gold merged")
	}
}
func TestFreshAccountSeedsOnceAcrossRoles(t *testing.T) {
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "fresh.sqlite"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	if e = s.OpenQuests(ctx); e != nil {
		t.Fatal(e)
	}
	if e = s.EnsureCeraWallet(ctx); e != nil {
		t.Fatal(e)
	}
	a, e := s.Create(ctx, "NewA", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	b, e := s.Create(ctx, "NewB", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	if v, e := s.Cera(ctx, a.ID, 500); e != nil || v != 500 {
		t.Fatal(v, e)
	}
	if _, e = s.SpendCera(ctx, a.ID, 20); e != nil {
		t.Fatal(e)
	}
	if v, e := s.Cera(ctx, b.ID, 9999); e != nil || v != 480 {
		t.Fatal(v, e)
	}
}
