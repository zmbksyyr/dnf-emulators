package main

import (
	"context"
	"dfolan/internal/catalog"
	"dfolan/internal/catalog/pvf"
	"dfolan/internal/database"
	"dfolan/internal/dungeon"
	"dfolan/internal/inventory"
	"dfolan/internal/localgm"
	"dfolan/internal/loot"
	"encoding/json"
	"path/filepath"
	"strings"
	"testing"
)

func TestDungeonTicketTransactionReplayAndSwitch(t *testing.T) {
	dungeonTicketFree.Store(false)
	t.Cleanup(func() { dungeonTicketFree.Store(false) })
	ctx := context.Background()
	store, err := database.Open(ctx, database.Config{Driver: database.DriverSQLite, SQLitePath: filepath.Join(t.TempDir(), "tickets.sqlite3")})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(store.Close)
	account, err := store.DevelopmentAccount(ctx, "ticket-test")
	if err != nil {
		t.Fatal(err)
	}
	state, err := inventory.SaveBag(json.RawMessage(`{"opaque":19}`), inventory.Bag{Version: "ordinary-bag-v1", Items: []inventory.BagItem{{Slot: 121, Template: 10401345, Amount: 2}}})
	if err != nil {
		t.Fatal(err)
	}
	role, err := store.CreateCharacter(ctx, database.Character{AccountID: account, Name: "ticket-one", Request: []byte{1}, ConfigVersion: pvf.ArchiveSnapshot{Checksum: strings.Repeat("a", 64)}.SaveIdentity(), State: state}, 2)
	if err != nil {
		t.Fatal(err)
	}
	w := &worldSession{store: store, account: account, role: role, loot: &loot.Service{Catalog: catalog.LootCatalog{Items: map[uint32]catalog.LootItem{10401345: {ID: 10401345, Kind: "stackable"}}}}}
	run := &dungeon.Session{RunID: "one", Definition: catalog.DungeonDefinition{ID: 100005063, Script: catalog.ScriptRecord{Cells: []pvf.Token{{Type: 3, Text: "[required item]"}, {Value: 10401345}, {Value: 1}, {Value: 1}, {Type: 3, Text: "[/required item]"}}}}}
	for _, id := range []string{"one", "one", "two"} {
		run.RunID = id
		if _, err = w.chargeDungeonTickets(ctx, run); err != nil {
			t.Fatal(err)
		}
	}
	bag, err := inventory.ReadBag(w.role.State)
	if err != nil || len(bag.Items) != 0 {
		t.Fatalf("replay charged twice: %v %v", bag, err)
	}
	run.RunID = "three"
	if _, err = w.chargeDungeonTickets(ctx, run); err == nil {
		t.Fatal("empty inventory admitted")
	}
	reg := &onlineGMRegistry{}
	res := reg.execute(ctx, localgm.Request{Path: "/dungeon-ticket-free", Body: json.RawMessage(`{"free":true}`)})
	if res.Status != 200 {
		t.Fatal(res)
	}
	if _, err = w.chargeDungeonTickets(ctx, run); err != nil {
		t.Fatal(err)
	}
	reg.execute(ctx, localgm.Request{Path: "/dungeon-ticket-free", Body: json.RawMessage(`{"free":false}`)})
	if _, err = w.chargeDungeonTickets(ctx, run); err == nil {
		t.Fatal("switch off did not restore gate")
	}
	var fields map[string]json.RawMessage
	if json.Unmarshal(w.role.State, &fields) != nil || string(fields["opaque"]) != "19" {
		t.Fatal("unrelated save fields lost")
	}
}
