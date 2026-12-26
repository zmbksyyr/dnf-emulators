package characters

import (
	"context"
	"dnflocal/internal/catalog"
	"errors"
	"testing"
)

func TestShopMaterialPurchaseSplitStacksQuantityAndRollback(t *testing.T) {
	s, role := boosterStore(t)
	ctx := context.Background()
	if e := s.OpenQuests(ctx); e != nil {
		t.Fatal(e)
	}
	if _, e := s.db.Exec("INSERT INTO wallets(character_id,gold) VALUES(?,1000)", role); e != nil {
		t.Fatal(e)
	}
	if _, e := s.db.Exec("INSERT INTO stackable_items VALUES(?,121,490708135,2),(?,122,490708135,3),(?,123,3037,4)", role, role, role); e != nil {
		t.Fatal(e)
	}
	req := BuyRequest{Template: 490711329, Quantity: 3}
	cost := []catalog.QuestMaterial{{Template: 490708135, Amount: 1}, {Template: 3037, Amount: 2}}
	_, _, e := s.BuyItem(ctx, role, "fail", req, 10, 0, true, 1000, 65, 120, cost...)
	var missing *MissingMaterialError
	if !errors.As(e, &missing) || missing.Template != 3037 || missing.Need != 6 {
		t.Fatal(e)
	}
	var n int
	s.db.QueryRow("SELECT sum(quantity) FROM stackable_items WHERE character_id=? AND template=490708135", role).Scan(&n)
	if n != 5 {
		t.Fatal("early material debit not rolled back", n)
	}
	gold, _ := s.Gold(ctx, role)
	if gold != 1000 {
		t.Fatal(gold)
	}
	got, gold, e := s.BuyItem(ctx, role, "ok", req, 0, 0, true, 1000, 65, 120, cost[:1]...)
	if e != nil || gold != 1000 || got.Item.Quantity != 3 {
		t.Fatal(got, gold, e)
	}
	s.db.QueryRow("SELECT sum(quantity) FROM stackable_items WHERE character_id=? AND template=490708135", role).Scan(&n)
	if n != 2 {
		t.Fatal("wrong multiplied cost", n)
	}
	// All output slots full: debit rolls back, including remaining material.
	for slot := 65; slot <= 120; slot++ {
		s.db.Exec("INSERT OR IGNORE INTO stackable_items VALUES(?,?,1000,1)", role, slot)
	}
	req.Template = 4000
	req.Quantity = 1
	if _, _, e = s.BuyItem(ctx, role, "full", req, 10, 0, true, 1, 65, 120, cost[:1]...); e == nil {
		t.Fatal("full bag accepted")
	}
	s.db.QueryRow("SELECT sum(quantity) FROM stackable_items WHERE character_id=? AND template=490708135", role).Scan(&n)
	gold, _ = s.Gold(ctx, role)
	if n != 2 || gold != 1000 {
		t.Fatal("full bag cost lost", n, gold)
	}
}
