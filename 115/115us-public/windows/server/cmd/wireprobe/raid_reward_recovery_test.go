package main

import (
	"context"
	"dfolan/internal/catalog"
	"dfolan/internal/catalog/pvf"
	"dfolan/internal/database"
	"dfolan/internal/inventory"
	"dfolan/internal/loot"
	"dfolan/internal/workflow"
	"encoding/json"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func TestRaidRewardRecoveryUsesFrozenParcelsBeforeInventory(t *testing.T) {
	ctx := context.Background()
	store, err := database.Open(ctx, database.Config{Driver: database.DriverSQLite, SQLitePath: filepath.Join(t.TempDir(), "raid-entry.sqlite3")})
	if err != nil {
		t.Fatal(err)
	}
	defer store.Close()
	account, err := store.DevelopmentAccount(ctx, "raid-entry")
	if err != nil {
		t.Fatal(err)
	}
	source := pvf.ArchiveSnapshot{Checksum: strings.Repeat("a", 64)}
	role, err := store.CreateCharacter(ctx, database.Character{AccountID: account, Name: "raid-entry", Request: []byte{1}, ConfigVersion: source.SaveIdentity(), State: json.RawMessage(`{"unrelated":true}`)}, 1)
	if err != nil {
		t.Fatal(err)
	}
	role.WireID = 93
	lootService := &loot.Service{Catalog: catalog.LootCatalog{Source: source, Items: map[uint32]catalog.LootItem{21: {Kind: "stackable", StackableType: "[etc]", StackLimit: 100}}}, BagRules: inventory.BagRules{Source: source.Checksum, Slots: map[string][2]uint16{"[etc]": {68, 69}}}}
	client := &gameConnection{gatewayRuntime: &gatewayRuntime{gameStore: store, lootService: lootService}, event: func(e map[string]any) { t.Errorf("unexpected recovery failure: %v", e) }}
	// Ordinary old saves do not receive a fabricated clear or ledger write.
	ordinary := client.recoverSourceRaidRewards(ctx, role)
	if string(ordinary.State) != string(role.State) {
		t.Fatal("empty recovery changed old save")
	}
	rules := &catalog.RaidSourceRules{Header: catalog.ScriptRecord{Path: "fixture/raid.etc", SHA256: "header"}, WeeklyClears: 1, WeeklyRewards: 1, Modes: map[string][]catalog.RaidSourcePhase{"normal": {{}}}, Rewards: &catalog.RaidSourceRewards{Source: catalog.ScriptRecord{Path: "reward.etc", SHA256: "reward"}, Modes: map[string]catalog.DelezieModeRewards{"normal": {Rewards: []catalog.DelezieRewardRow{{Row: 1, Kind: "party_card", Weight: 1, Template: 21}}}}}}
	svc := &workflow.SourceRaidRewardService{Store: store, Awarder: &inventory.Awarder{Catalog: lootService.Catalog, Rules: lootService.BagRules}}
	role, _, err = svc.FreezePersonal(ctx, role, source, rules, "normal", "owned-clear", false, time.Now())
	if err != nil {
		t.Fatal(err)
	}
	recovered := client.recoverSourceRaidRewards(ctx, role)
	bag, err := inventory.ReadBag(recovered.State)
	if err != nil || recovered.WireID != 93 || len(bag.Items) != 1 || bag.Items[0].Template != 21 || bag.Items[0].Amount != 1 {
		t.Fatal(recovered, bag, err)
	}
	// Re-enter with the old pre-grant role snapshot: persistent receipt must
	// restore the latest saved bag, not award again or overwrite newer state.
	again := client.recoverSourceRaidRewards(ctx, role)
	if string(again.State) != string(recovered.State) {
		t.Fatal("reconnect duplicated or lost rewards")
	}
}
