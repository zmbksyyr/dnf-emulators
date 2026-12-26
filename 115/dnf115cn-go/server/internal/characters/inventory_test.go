package characters

import (
	"context"
	"path/filepath"
	"testing"
)

func TestRequiredDropCollectEquipAndReopenPreserveOneItem(t *testing.T) {
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), "state.db")
	s, e := Open(path)
	if e != nil {
		t.Fatal(e)
	}
	role, e := s.Create(ctx, "DropTest", 16, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	a, e := s.Collect(ctx, role.ID, "run-a:8192", 400320513, 0)
	if e != nil {
		t.Fatal(e)
	}
	b, e := s.Collect(ctx, role.ID, "run-a:8192", 400320513, 0)
	if e != nil || a.ID != b.ID {
		t.Fatal("pickup was duplicated")
	}
	if _, e = s.MoveItem(ctx, role.ID, 0, a.Slot, 3, 21, a.Template); e != nil {
		t.Fatal(e)
	}
	for i := 0; i < 2; i++ {
		xp, _, e := s.AddExperience(ctx, role.ID, "death:a:4097", 30, func(uint64) byte { return 1 })
		if e != nil || xp != 30 {
			t.Fatalf("experience replay: %d %v", xp, e)
		}
	}
	s.Close()
	s, e = Open(path)
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	items, e := s.Items(ctx, role.ID)
	if e != nil || len(items) != 1 || items[0].ID != a.ID || items[0].Space != 3 || items[0].Slot != 21 {
		t.Fatal("equipped item not durably retained")
	}
}
