package characters

import (
	"context"
	"path/filepath"
	"testing"
)

func TestExplicitLegacyCeraPreservesBalancesWithoutMigration(t *testing.T) {
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "legacy.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	if e = s.OpenQuests(ctx); e != nil {
		t.Fatal(e)
	}
	if e = s.EnsureCeraWallet(ctx); e != nil {
		t.Fatal(e)
	}
	a, e := s.Create(ctx, "One", 0, make([]byte, 10))
	if e != nil {
		t.Fatal(e)
	}
	b, e := s.Create(ctx, "Two", 0, make([]byte, 10))
	if e != nil {
		t.Fatal(e)
	}
	if _, e = s.db.Exec(`INSERT INTO wallets(character_id,gold,cera,cera_seeded) VALUES(?,0,900,1),(?,0,700,1)`, a.ID, b.ID); e != nil {
		t.Fatal(e)
	}
	if e = s.EnableLegacyCera(ctx); e != nil {
		t.Fatal(e)
	}
	if n, e := s.Cera(ctx, a.ID, 99999); e != nil || n != 900 {
		t.Fatalf("%d %v", n, e)
	}
	if n, e := s.SpendCera(ctx, a.ID, 10); e != nil || n != 890 {
		t.Fatalf("%d %v", n, e)
	}
	if n, e := s.StoredCera(ctx, b.ID); e != nil || n != 700 {
		t.Fatalf("other role %d %v", n, e)
	}
	var n int
	s.db.QueryRow(`SELECT count(*) FROM account_cera_v109`).Scan(&n)
	if n != 0 {
		t.Fatal("implicit account migration")
	}
	if e = s.MigrateAccountCera(ctx, b.ID, 700); e != nil {
		t.Fatal(e)
	}
	if e = s.EnableLegacyCera(ctx); e == nil {
		t.Fatal("allowed rollback of account wallet")
	}
}
