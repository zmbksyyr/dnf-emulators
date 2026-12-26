package characters

import (
	"context"
	"path/filepath"
	"testing"
)

func TestInventoryExpansionStagesPersistAndDoNotConsumeWrongTicket(t *testing.T) {
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), "bag.db")
	s, e := Open(path)
	if e != nil {
		t.Fatal(e)
	}
	defer func() { s.Close() }()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	if e = s.OpenInventoryUpgrade(ctx); e != nil {
		t.Fatal(e)
	}
	r, e := s.Create(ctx, "Bag", 0, make([]byte, 10))
	if e != nil {
		t.Fatal(e)
	}
	if _, e = s.db.Exec(`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(?,66,2660296,2),(?,67,2660297,1),(?,68,2683675,1)`, r.ID, r.ID, r.ID); e != nil {
		t.Fatal(e)
	}
	if _, _, e = s.UpgradeInventory(ctx, r.ID, 67); e == nil {
		t.Fatal("out of order accepted")
	}
	item, n, e := s.UpgradeInventory(ctx, r.ID, 66)
	if e != nil || n != 1 || item.Quantity != 1 {
		t.Fatalf("%+v %d %v", item, n, e)
	}
	if _, _, e = s.UpgradeInventory(ctx, r.ID, 66); e == nil {
		t.Fatal("duplicate stage consumed")
	}
	for i, slot := range []uint16{67, 68} {
		item, n, e = s.UpgradeInventory(ctx, r.ID, slot)
		if e != nil || n != uint16(i+2) || item.Quantity != 0 {
			t.Fatalf("%+v %d %v", item, n, e)
		}
	}
	s.Close()
	s, e = Open(path)
	if e != nil {
		t.Fatal(e)
	}
	n, e = s.InventoryExpansion(ctx, r.ID)
	if e != nil || n != 3 {
		t.Fatalf("reopen %d %v", n, e)
	}
	if _, _, e = s.UpgradeInventory(ctx, r.ID, 66); e == nil {
		t.Fatal("max level consumed")
	}
	var q int
	s.db.QueryRow(`SELECT quantity FROM stackable_items WHERE character_id=? AND slot=66`, r.ID).Scan(&q)
	if q != 1 {
		t.Fatalf("refused ticket lost %d", q)
	}
}
