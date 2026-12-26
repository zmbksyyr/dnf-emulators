package characters

import (
	"context"
	"path/filepath"
	"testing"
)

func TestDisjointEquipmentIsAtomicAndReplaySafe(t *testing.T) {
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "disjoint.sqlite"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	r, e := s.Create(ctx, "disjoint-role", 0, make([]byte, 10))
	if e != nil {
		t.Fatal(e)
	}
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	source, e := s.Collect(ctx, r.ID, "disjoint:source", 400320513, 0)
	if e != nil {
		t.Fatal(e)
	}
	reward, e := s.DisjointEquipment(ctx, r.ID, source.Slot, source.Template, 3037, 3, 1000, 65, 120)
	if e != nil || reward.Slot != 65 || reward.Template != 3037 || reward.Quantity != 3 {
		t.Fatalf("reward=%+v err=%v", reward, e)
	}
	if _, e = s.DisjointEquipment(ctx, r.ID, source.Slot, source.Template, 3037, 3, 1000, 65, 120); e == nil {
		t.Fatal("disjoint replay duplicated reward")
	}
	items, e := s.Items(ctx, r.ID)
	if e != nil || len(items) != 1 || items[0].Template != 3037 || items[0].Quantity != 3 {
		t.Fatalf("items=%+v err=%v", items, e)
	}
}

func TestDisjointEquipmentBatchConsumesAllSourcesAndMergesOneMaterialStack(t *testing.T) {
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "disjoint-batch.sqlite"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	r, e := s.Create(ctx, "disjoint-batch", 0, make([]byte, 10))
	if e != nil {
		t.Fatal(e)
	}
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	a, e := s.Collect(ctx, r.ID, "batch:a", 400320513, 0)
	if e != nil {
		t.Fatal(e)
	}
	b, e := s.Collect(ctx, r.ID, "batch:b", 400320514, 0)
	if e != nil {
		t.Fatal(e)
	}
	reward, e := s.DisjointEquipmentBatch(ctx, r.ID, []uint16{a.Slot, b.Slot}, []uint32{a.Template, b.Template}, 3037, 7, 0, 121, 176)
	if e != nil || reward.Slot != 121 || reward.Quantity != 7 {
		t.Fatalf("reward=%+v err=%v", reward, e)
	}
	items, e := s.Items(ctx, r.ID)
	if e != nil || len(items) != 1 || items[0].Template != 3037 || items[0].Quantity != 7 {
		t.Fatalf("items=%+v err=%v", items, e)
	}
}
