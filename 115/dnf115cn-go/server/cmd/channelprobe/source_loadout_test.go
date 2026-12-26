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

func TestSourceLoadoutSurvivesUnequipAndReopen(t *testing.T) {
	const source = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	c, e := catalog.LoadStarter("../../../data/catalog/starter.json", source)
	if e != nil {
		t.Fatal(e)
	}
	g, e := catalog.LoadGameplay("../../../data/catalog/gameplay.json", source)
	if e != nil {
		t.Fatal(e)
	}
	h, e := catalog.LoadHotbar("../../configs/initial-hotbar.json", source)
	if e != nil {
		t.Fatal(e)
	}
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), "items.sqlite")
	s, e := characters.Open(path, characters.Policy{InitialFatigue: 156})
	if e != nil {
		t.Fatal(e)
	}
	defer func() { s.Close() }()
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	options, _ := hex.DecodeString("00000000ff00010000000000")
	r, e := s.Create(ctx, "SourceGear", 16, options)
	if e != nil {
		t.Fatal(e)
	}
	state, e := s.EnsureInitial(ctx, r, c)
	if e != nil {
		t.Fatal(e)
	}
	if e = s.EnsureInitialEquipment(ctx, r, c, g); e != nil {
		t.Fatal(e)
	}
	items, e := s.Items(ctx, r.ID)
	if e != nil || len(items) != 6 {
		t.Fatal("source initial loadout missing", items, e)
	}
	var chosen characters.Item
	for _, item := range items {
		if item.Slot == 12 {
			chosen = item
		}
	}
	if _, e = s.MoveItem(ctx, r.ID, 3, 12, 0, 9, chosen.Template); e != nil {
		t.Fatal(e)
	}
	s.Close()
	s, e = characters.Open(path, characters.Policy{InitialFatigue: 156})
	if e != nil {
		t.Fatal(e)
	}
	if e = s.EnsureInitialEquipment(ctx, r, c, g); e != nil {
		t.Fatal(e)
	}
	items, e = s.Items(ctx, r.ID)
	if e != nil || len(items) != 6 {
		t.Fatal("relogin duplicated or lost initial gear", e)
	}
	plan, e := prepareEntry(r, state, c, h)
	if e != nil {
		t.Fatal(e)
	}
	plan = withInventory(plan, items, r.Level, 0, vaultContents{Capacity: 8})
	saw565Detail := false
	for _, p := range plan {
		if p.Name == "actor_detail" && gamewire.IsEntry565ActorDetail(p.Body) {
			saw565Detail = true
		}
		if p.Name == "worn_restored" || p.Name == "inventory_restored" || p.Name == "experience_restored" {
			t.Fatalf("unvalidated legacy packet %s queued for 56.5 relogin", p.Name)
		}
	}
	if !saw565Detail {
		t.Fatal("56.5 actor_detail missing from entry plan")
	}
	prof, _ := c.Profession(16)
	bindings, e := h.Resolve(prof, state.Skills)
	if e != nil || len(bindings) != 4 || bindings[169] != 0 || bindings[3] != 1 || bindings[190] != 2 || bindings[36] != 3 {
		t.Fatal("PVF common skill order changed", bindings, e)
	}
	if _, exists := bindings[452]; exists {
		t.Fatal("dedicated chain control occupied normal hotbar")
	}
}
