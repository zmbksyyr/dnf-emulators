package characters

import (
	"context"
	"fmt"
	"path/filepath"
	"testing"
)

func sellStore(t *testing.T) (*Store, int64) {
	t.Helper()
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "state.db"))
	if e != nil {
		t.Fatal(e)
	}
	t.Cleanup(func() { s.Close() })
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	if e = s.OpenQuests(ctx); e != nil {
		t.Fatal(e)
	}
	role, e := s.Create(ctx, "SellTest", 16, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	return s, role.ID
}

func TestSellItemsRemovesTheStoredEquipmentAndCreditsTheWallet(t *testing.T) {
	ctx := context.Background()
	s, role := sellStore(t)
	item, e := s.Collect(ctx, role, "run:8192", 100261068, 40)
	if e != nil {
		t.Fatal(e)
	}
	unit := func(template uint32) (uint32, error) {
		if template != 100261068 {
			return 0, fmt.Errorf("unexpected template %d", template)
		}
		return 216, nil
	}
	req := SellRequest{Entries: []SellEntry{{Space: 0, Slot: item.Slot, Count: 1}}}
	sold, gold, e := s.SellItems(ctx, role, req, unit)
	if e != nil {
		t.Fatal(e)
	}
	if len(sold) != 1 || sold[0].Template != 100261068 || sold[0].Unit != 216 {
		t.Fatalf("sold rows %+v", sold)
	}
	if gold != 216 {
		t.Fatalf("wallet balance %d", gold)
	}
	items, e := s.Items(ctx, role)
	if e != nil {
		t.Fatal(e)
	}
	for _, row := range items {
		if row.Template == 100261068 {
			t.Fatal("the sold equipment is still stored")
		}
	}
	if _, _, e = s.SellItems(ctx, role, req, unit); e == nil {
		t.Fatal("selling the same slot twice must be refused")
	}
}

func TestSellItemsRefusesTheWholeBatchWhenOneRowIsWrong(t *testing.T) {
	ctx := context.Background()
	s, role := sellStore(t)
	item, e := s.Collect(ctx, role, "run:8192", 100261068, 40)
	if e != nil {
		t.Fatal(e)
	}
	unit := func(uint32) (uint32, error) { return 216, nil }
	req := SellRequest{Entries: []SellEntry{
		{Space: 0, Slot: item.Slot, Count: 1},
		{Space: 0, Slot: item.Slot + 1, Count: 1},
	}}
	if _, _, e = s.SellItems(ctx, role, req, unit); e == nil {
		t.Fatal("a batch naming an empty slot must be refused")
	}
	items, e := s.Items(ctx, role)
	if e != nil {
		t.Fatal(e)
	}
	if len(items) != 1 {
		t.Fatalf("the refused batch changed the bag: %+v", items)
	}
	gold, e := s.Gold(ctx, role)
	if e != nil || gold != 0 {
		t.Fatalf("the refused batch credited %d gold (%v)", gold, e)
	}
	if _, _, e = s.SellItems(ctx, role, SellRequest{Entries: []SellEntry{{Space: 3, Slot: 12, Count: 1}}}, unit); e == nil {
		t.Fatal("an unverified item space must be refused")
	}
}
