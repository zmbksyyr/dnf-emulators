package characters

import (
	"context"
	"path/filepath"
	"testing"
)

// Arad Odyssey's create/level rewards are booster boxes, so they belong on the
// consumable page and not in the equipment block. The page comes from the
// item's own [stackable type], which is why the caller must pass the kind.
func TestGrantBagItemUsesTheKindPage(t *testing.T) {
	s, e := Open(filepath.Join(t.TempDir(), "bagreward.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	ctx := context.Background()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	r, e := s.Create(ctx, "BagReward", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	// [booster] has no dedicated page in StackableSlotRange, so it takes the
	// default consumable page 65-120.
	row, e := s.GrantBagItem(ctx, r.ID, "odyssey-create-reward:test", 10417791, 1, 0, "[booster selection]")
	if e != nil {
		t.Fatal(e)
	}
	if row.Template != 10417791 || row.Slot < 65 || row.Slot > 120 {
		t.Fatalf("reward placed at slot %d for template %d", row.Slot, row.Template)
	}
	if row.Quantity != 1 {
		t.Fatalf("quantity %d", row.Quantity)
	}
	items, e := s.Items(ctx, r.ID)
	if e != nil {
		t.Fatal(e)
	}
	found := false
	for _, i := range items {
		if i.Template == 10417791 && i.Space == 0 && i.Quantity == 1 {
			found = true
		}
	}
	if !found {
		t.Fatalf("reward is not in the space-0 bag list: %+v", items)
	}
}

// The receipt key is the whole idempotency contract: a replayed create must not
// duplicate the box or move it.
func TestGrantBagItemReplayIsIdempotent(t *testing.T) {
	s, e := Open(filepath.Join(t.TempDir(), "bagreplay.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	ctx := context.Background()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	r, e := s.Create(ctx, "BagReplay", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	first, e := s.GrantBagItem(ctx, r.ID, "odyssey-level-reward:test", 10419348, 1, 0, "[booster]")
	if e != nil {
		t.Fatal(e)
	}
	second, e := s.GrantBagItem(ctx, r.ID, "odyssey-level-reward:test", 10419348, 1, 0, "[booster]")
	if e != nil {
		t.Fatal(e)
	}
	if first.Slot != second.Slot || first.Quantity != second.Quantity {
		t.Fatalf("replay moved the reward: %+v then %+v", first, second)
	}
	items, e := s.Items(ctx, r.ID)
	if e != nil {
		t.Fatal(e)
	}
	count := 0
	for _, i := range items {
		if i.Template == 10419348 {
			count++
		}
	}
	if count != 1 {
		t.Fatalf("replay produced %d rows", count)
	}
}

// A kind with no sourced page must be refused instead of dropped into an
// arbitrary page: the client rejects the whole bag once an item sits in a page
// it does not belong to.
func TestGrantBagItemRefusesUnmappedKind(t *testing.T) {
	s, e := Open(filepath.Join(t.TempDir(), "bagkind.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	ctx := context.Background()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	r, e := s.Create(ctx, "BagKind", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	if _, e = s.GrantBagItem(ctx, r.ID, "odyssey-create-reward:test", 10417791, 1, 0, "[flag gem]"); e == nil {
		t.Fatal("unmapped kind was accepted")
	}
}
