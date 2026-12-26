package main

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"encoding/hex"
	"path/filepath"
	"testing"
)

func TestCapturedSeriaMaterialPurchaseMaintainsCurrencies(t *testing.T) {
	shops, e := catalog.LoadShops("../../../data/catalog/shops-v118.json", boosterSource)
	if e != nil {
		t.Fatal(e)
	}
	raw, _ := hex.DecodeString("21a93f1d010000000f000000020000000703000000000000")
	req, e := characters.DecodeBuyRequest(raw)
	if e != nil {
		t.Fatal(e)
	}
	def, e := shops.Item(req.Shop, int32(req.NPC), req.Slot, req.Template)
	if e != nil {
		t.Fatal(e)
	}
	s, e := characters.Open(filepath.Join(t.TempDir(), "exchange.db"))
	if e != nil {
		t.Fatal(e)
	}
	defer s.Close()
	ctx := context.Background()
	for _, open := range []func(context.Context) error{s.OpenGameplay, s.OpenQuests, s.EnsureCeraWallet} {
		if e = open(ctx); e != nil {
			t.Fatal(e)
		}
	}
	if e = s.EnableLegacyCera(ctx); e != nil {
		t.Fatal(e)
	}
	r, e := s.Create(ctx, "Exchange", 11, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	if _, e = s.CollectGold(ctx, r.ID, "initial", 1000); e != nil {
		t.Fatal(e)
	}
	if _, e = s.Cera(ctx, r.ID, 500); e != nil {
		t.Fatal(e)
	}
	if _, e = s.GrantBagItem(ctx, r.ID, "cost", 490708135, 2, 0, "[lucky box]"); e != nil {
		t.Fatal(e)
	}
	lo, hi, ok := characters.StackableSlotRange(def.Kind)
	if !ok {
		t.Fatal(def.Kind)
	}
	item, gold, e := s.BuyItem(ctx, r.ID, "exchange", req, def.Price, def.Durability, def.Stackable, def.StackLimit, lo, hi, def.PurchaseMaterials...)
	if e != nil {
		t.Fatal(e)
	}
	cera, e := s.StoredCera(ctx, r.ID)
	if e != nil {
		t.Fatal(e)
	}
	ack := gamewire.BoughtItem(gold, item.Item, 0, cera)
	if gold != 1000 || cera != 500 || binary.LittleEndian.Uint32(ack[13:]) != 500 || item.Item.Template != 490711329 {
		t.Fatal(gold, cera, item)
	}
	items, e := s.Items(ctx, r.ID)
	if e != nil {
		t.Fatal(e)
	}
	have := map[uint32]uint32{}
	for _, v := range items {
		have[v.Template] += v.Quantity
	}
	if have[490708135] != 1 || have[490711329] != 1 {
		t.Fatal(have)
	}
}
