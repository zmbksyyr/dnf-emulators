package characters

import (
	"context"
	"fmt"
	"path/filepath"
	"testing"
)

func TestCreationPersistsAndDuplicateRollsBack(t *testing.T) {
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), "characters.sqlite")
	s, e := Open(path, Policy{InitialFatigue: 156})
	if e != nil {
		t.Fatal(e)
	}
	first, e := s.Create(ctx, "LocalTest01", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	if _, e = s.Create(ctx, "localtest01", 1, make([]byte, 12)); e == nil {
		t.Fatal("duplicate name accepted")
	}
	rows, e := s.List(ctx)
	if e != nil || len(rows) != 1 {
		t.Fatalf("failed request changed roster: %v %v", rows, e)
	}
	s.Close()
	s, e = Open(path, Policy{InitialFatigue: 80})
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	rows, e = s.List(ctx)
	if e != nil || len(rows) != 1 || rows[0].ID != first.ID || rows[0].Name != first.Name || rows[0].Level != 1 || rows[0].Fatigue != 156 {
		t.Fatalf("reopen lost role: %v %v", rows, e)
	}
	available, e := s.Available(ctx, "LOCALTEST01")
	if e != nil || available {
		t.Fatal("persisted uniqueness lost")
	}
}

func TestCreationUsesCurrentClientCapacityBeyondOldEightSlotLimit(t *testing.T) {
	ctx := context.Background()
	store, err := Open(filepath.Join(t.TempDir(), "capacity.sqlite"), Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatal(err)
	}
	defer store.Close()
	for index := 0; index < 10; index++ {
		role, err := store.Create(ctx, fmt.Sprintf("Capacity%02d", index), 0, make([]byte, 12))
		if err != nil {
			t.Fatal(index, err)
		}
		if role.Slot != uint16(index) {
			t.Fatalf("role %d slot=%d", index, role.Slot)
		}
	}
	roles, err := store.List(ctx)
	if err != nil || len(roles) != 10 {
		t.Fatal(len(roles), err)
	}
}
