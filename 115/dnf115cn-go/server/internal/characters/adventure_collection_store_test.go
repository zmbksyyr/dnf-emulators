package characters

import (
	"context"
	"path/filepath"
	"testing"
)

func adventureStore(t *testing.T) (*Store, int64) {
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
	role, e := s.Create(ctx, "AdventureTest", 16, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	return s, role.ID
}

// 2026-09-16 v78 实测:图鉴点亮(NOTI1331 + NOTI2425)通过后恢复消耗语义——
// 登记把该格装备从主背包删除并写入登记表,同一格第二次被拒。
func TestRegisterAdventureCollectionItemTransfersTheEquipment(t *testing.T) {
	ctx := context.Background()
	s, role := adventureStore(t)
	item, e := s.Collect(ctx, role, "quest:21650:0", 100261068, 40)
	if e != nil {
		t.Fatal(e)
	}
	source := "source-hash"
	reg := AdventureRegistration{Mode: 0, Space: 1, Kind: 0, Slot: uint32(item.Slot)}
	template, e := s.RegisterAdventureCollectionItem(ctx, role, source, reg)
	if e != nil {
		t.Fatal(e)
	}
	if template != 100261068 {
		t.Fatalf("registered template %d", template)
	}
	items, e := s.Items(ctx, role)
	if e != nil {
		t.Fatal(e)
	}
	for _, row := range items {
		if row.Template == 100261068 {
			t.Fatal("the transferred equipment is still stored")
		}
	}
	registered, e := s.AdventureRegistered(ctx, role, source)
	if e != nil {
		t.Fatal(e)
	}
	if !registered[100261068] {
		t.Fatalf("registration missing: %+v", registered)
	}
	if _, e = s.RegisterAdventureCollectionItem(ctx, role, source, reg); e == nil {
		t.Fatal("registering an emptied slot twice must be refused")
	}
}

func TestRegisterAdventureCollectionItemRefusesAnEmptySlot(t *testing.T) {
	ctx := context.Background()
	s, role := adventureStore(t)
	if _, e := s.RegisterAdventureCollectionItem(ctx, role, "source-hash", AdventureRegistration{Space: 1, Kind: 0, Slot: 40}); e == nil {
		t.Fatal("an empty slot must be refused")
	}
	items, e := s.Items(ctx, role)
	if e != nil {
		t.Fatal(e)
	}
	if len(items) != 0 {
		t.Fatalf("a refused registration changed the bag: %+v", items)
	}
}
