package admin

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"dfolauncher/gm/internal/servercompat/storage"
	"errors"
	"testing"
)

// The fixture is a new temporary SQLite database; no live player storage.
func TestWardrobeMailDebitAtomicAndIdempotent(t *testing.T) {
	ctx := context.Background()
	store := refineFixtureStore(t)
	svc := &Service{Store: store, Awarder: refineFixtureAwarder(t)}
	if _, err := store.ApplyGrant(ctx, storage.Grant{ID: "seed", AccountID: 1, Cera: 1500, Operator: "test", Reason: "fixture"}, nil); err != nil {
		t.Fatal(err)
	}
	g := storage.Grant{ID: "wardrobe:1:test", AccountID: 1, Character: 1, Delivery: "mail", Cera: -1000, Items: []storage.GrantItem{{Template: 1001, Amount: 1}}, Reason: "fixture", Operator: "player-wardrobe"}
	if _, _, err := svc.Apply(ctx, g); err == nil {
		t.Fatal("ordinary GM mail unexpectedly accepted a debit")
	}
	r, applied, err := svc.ApplyMailPurchase(ctx, g)
	if err != nil || !applied || r.Cera != 500 || len(r.MailIDs) != 1 {
		t.Fatalf("purchase=%+v applied=%v err=%v", r, applied, err)
	}
	for n := 0; n < 3; n++ {
		retry, applied, err := svc.ApplyMailPurchase(ctx, g)
		if err != nil || applied || len(retry.MailIDs) != 1 || retry.MailIDs[0] != r.MailIDs[0] || retry.Cera != 500 {
			t.Fatalf("retry=%+v applied=%v err=%v", retry, applied, err)
		}
	}
	g.ID = "wardrobe:1:insufficient"
	if _, _, err = svc.ApplyMailPurchase(ctx, g); err == nil {
		t.Fatal("insufficient funds purchase accepted")
	}
	g.Cera = -100
	g.ID = "wardrobe:1:wrong-role"
	g.Character = 999
	if _, _, err = svc.ApplyMailPurchase(ctx, g); err == nil {
		t.Fatal("invalid recipient accepted")
	}
	g.Character = 1
	g.ID = "wardrobe:1:policy-changed"
	if _, _, err = svc.ApplyMailPurchase(ctx, g, func(dbx.Tx, storage.Character) error { return errors.New("policy changed") }); err == nil {
		t.Fatal("transaction policy gate ignored")
	}
	balance, err := store.AccountCera(ctx, 1)
	if err != nil || balance != 500 {
		t.Fatalf("failed purchase deducted: balance=%d err=%v", balance, err)
	}
	var count int
	if err = store.DB.QueryRow(ctx, dbx.Portable(`SELECT COUNT(*) FROM character_mail`).Op("fixture count")).Scan(&count); err != nil || count != 1 {
		t.Fatalf("mail count=%d err=%v", count, err)
	}
	g.ID = "wardrobe:1:test"
	g.Character = 1
	if _, _, err = svc.ApplyMailPurchase(ctx, g); err == nil {
		t.Fatal("same order with changed price accepted")
	}
}
