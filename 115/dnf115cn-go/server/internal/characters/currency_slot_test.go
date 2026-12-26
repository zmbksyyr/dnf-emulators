package characters

import (
	"context"
	"path/filepath"
	"testing"
)

func TestSecondaryCurrencyDoesNotMirrorGold(t *testing.T) {
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "currency.sqlite"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	amount, e := s.SecondaryCurrency(ctx, 10)
	if e != nil || amount != 0 {
		t.Fatal(amount, e)
	}
	if _, e = s.db.Exec("INSERT INTO stackable_items VALUES(10,2,2,7)"); e != nil {
		t.Fatal(e)
	}
	amount, e = s.SecondaryCurrency(ctx, 10)
	if e != nil || amount != 7 {
		t.Fatal(amount, e)
	}
}

func TestStoredCeraNeverInitializesOrMutatesWallet(t *testing.T) {
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "cera.sqlite"))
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
	if _, e = s.StoredCera(ctx, 10); e == nil {
		t.Fatal("missing wallet silently became zero")
	}
	if _, e = s.db.Exec("INSERT INTO wallets(character_id,gold,cera,cera_seeded) VALUES(10,103031,922219,1)"); e != nil {
		t.Fatal(e)
	}
	if _, e = s.db.Exec("INSERT INTO characters(id,account,slot,name,name_key,profession,options,created_at,source_sha256) VALUES(10,'local-stage1',0,'Cera','cera',0,zeroblob(12),'test','test')"); e != nil {
		t.Fatal(e)
	}
	if e = s.MigrateAccountCera(ctx, 10, 922219); e != nil {
		t.Fatal(e)
	}
	for n := 0; n < 2; n++ {
		value, e := s.StoredCera(ctx, 10)
		if e != nil || value != 922219 {
			t.Fatal(value, e)
		}
	}
	gold, e := s.Gold(ctx, 10)
	if e != nil || gold != 103031 {
		t.Fatal(gold, e)
	}
}
