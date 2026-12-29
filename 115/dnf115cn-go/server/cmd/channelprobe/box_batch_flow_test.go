package main

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/hex"
	"path/filepath"
	"testing"
)

func TestActualDanjinBatchRequestAndSourceReward(t *testing.T) {
	c, e := catalog.LoadBoxRules("../../../data/catalog/boxes-v115.json", boosterSource)
	if e != nil {
		t.Fatal(e)
	}
	s, e := characters.Open(filepath.Join(t.TempDir(), "realbox.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	ctx := context.Background()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	r, e := s.Create(ctx, "BoxFlow", 11, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	box := c.Boxes[490711329]
	resolve := func(id uint32) (catalog.Item, bool) { v, ok := c.Items[id]; return v, ok }
	if _, e = s.GrantBagItem(ctx, r.ID, "test-boxes", box.Template, 10, 0, "[booster]"); e != nil {
		t.Fatal(e)
	}
	items, e := s.Items(ctx, r.ID)
	if e != nil || len(items) != 1 {
		t.Fatal(items, e)
	}
	slot := items[0].Slot
	if _, _, e = openBoosterBatch(s, r.ID, slot, box.Template, box, resolve, 10); e == nil {
		t.Fatal("missing material allowed")
	}
	items, _ = s.Items(ctx, r.ID)
	if items[0].Quantity != 10 {
		t.Fatal("failed call consumed boxes")
	}
	if _, e = s.GrantBagItem(ctx, r.ID, "test-material", box.NeedMaterial, 10, 0, "[material]"); e != nil {
		t.Fatal(e)
	}
	p, _ := hex.DecodeString("48000a0000000000")
	_, count, e := gamewire.DecodeWeightedBooster(p)
	if e != nil {
		t.Fatal(e)
	}
	used, granted, e := openBoosterBatch(s, r.ID, slot, box.Template, box, resolve, count)
	if e != nil || used.Quantity != 0 || len(granted) != 10 {
		t.Fatal(used, granted, e)
	}
	total := uint32(0)
	for _, g := range granted {
		if g.Template != 490711263 {
			t.Fatal(g)
		}
		total += g.Count
	}
	if total != 20 {
		t.Fatal(total)
	}
	ack := gamewire.UsedBooster(slot, box.Template, granted)
	if len(ack) != 19+15*10 {
		t.Fatal("result rows mismatch", len(ack))
	}
	items, _ = s.Items(ctx, r.ID)
	if len(items) != 1 || items[0].Template != 490711263 || items[0].Quantity != 20 {
		t.Fatal("persisted reward mismatch", items)
	}
}
