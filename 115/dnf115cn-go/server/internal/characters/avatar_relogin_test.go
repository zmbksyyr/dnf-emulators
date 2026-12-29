package characters

import (
	"context"
	"path/filepath"
	"reflect"
	"testing"
)

func TestAvatarWearRemoveAndReopenKeepEveryInstance(t *testing.T) {
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), "avatar-relogin.sqlite")
	s, err := Open(path, Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { s.Close() })
	r, err := s.Create(ctx, "avatar-relogin", 11, make([]byte, 10))
	if err != nil {
		t.Fatal(err)
	}
	if err = s.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	for i, tc := range []struct {
		template uint32
		slot     uint16
	}{
		{412500081, 3}, {412580072, 8}, {412600242, 10},
	} {
		item, err := s.Collect(ctx, r.ID, "avatar-test:"+string(rune(65+i)), tc.template, 0)
		if err != nil {
			t.Fatal(err)
		}
		if _, err = s.MoveItem(ctx, r.ID, 0, item.Slot, 1, uint16(i), tc.template); err != nil {
			t.Fatal(err)
		}
		if _, err = s.SwapEquipmentSlots(ctx, r.ID, 1, uint16(i), 3, tc.slot, tc.template, 0); err != nil {
			t.Fatal(err)
		}
	}
	before, err := s.Items(ctx, r.ID)
	if err != nil {
		t.Fatal(err)
	}
	if len(before) != 3 {
		t.Fatalf("worn items=%+v", before)
	}
	if err = s.Close(); err != nil {
		t.Fatal(err)
	}
	s, err = Open(path, Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatal(err)
	}
	after, err := s.Items(ctx, r.ID)
	if err != nil || !reflect.DeepEqual(after, before) {
		t.Fatalf("relogin lost items: before=%+v after=%+v err=%v", before, after, err)
	}
	for i, item := range after {
		if _, err = s.SwapEquipmentSlots(ctx, r.ID, 3, item.Slot, 1, uint16(i), item.Template, 0); err != nil {
			t.Fatal(err)
		}
	}
	bag, err := s.Items(ctx, r.ID)
	if err != nil || len(bag) != len(after) {
		t.Fatalf("remove lost items: %+v err=%v", bag, err)
	}
	for i, item := range bag {
		if item.Space != 1 || item.ID != after[i].ID || item.Template != after[i].Template {
			t.Fatalf("remove changed instance: %+v", item)
		}
	}
}
