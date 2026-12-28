package main

import (
	"context"
	"dfolan/internal/boostup"
	"dfolan/internal/catalog"
	"dfolan/internal/catalog/pvf"
	"dfolan/internal/character"
	"dfolan/internal/database"
	"dfolan/internal/inventory"
	"dfolan/internal/loot"
	"encoding/binary"
	"encoding/json"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

// Exercise the actual box/contract entry point with an isolated SQLite store.
// Calling the proof helper directly would miss the absent activation hook.
func TestBoostTrainingAfterContractActivation(t *testing.T) {
	installBoosterContractFixture(t)
	t.Setenv("DFO_CONTRACT_PURCHASE_CRASH_FIX", "1")
	booster, err := catalog.LoadBoosterCatalog("../../internal/catalog/testdata/booster-flow.json", "../../internal/catalog/testdata/booster-items.json")
	must115(t, err)
	embedded, err := character.EmbeddedFameRules()
	must115(t, err)
	encoded, err := json.Marshal(embedded)
	must115(t, err)
	var fame character.FameRules
	must115(t, json.Unmarshal(encoded, &fame))
	// Change the source-derived point fixture, not a production threshold.
	must115(t, json.Unmarshal([]byte(`{"item_points":{"20002":[{"set":16204,"point":1265,"awakening":0}]}}`), &fame))
	restoreFame, err := character.InstallFameRules(&fame)
	must115(t, err)
	t.Cleanup(restoreFame)
	source := pvf.ArchiveSnapshot{Checksum: strings.Repeat("a", 64)}
	equipment, err := inventory.NewEquipmentCatalog(inventory.EquipmentCatalog{
		Source: source,
		Rows: []inventory.EquipmentDefinition{{ID: 20002, Path: "equipment/test/boost.equ", SHA256: source.Checksum,
			Fields: map[string][]pvf.Token{
				"[equipment type]": {{Type: 6, Text: "[sword]"}},
				"[part set index]": {{Type: 0, Value: 16204}},
			}}},
	}, source.Checksum)
	must115(t, err)

	for _, tc := range []struct {
		name         string
		direct       bool
		seed         []uint8
		minimum      int32
		noPoints     bool
		inactive     bool
		wantProgress bool
	}{
		{name: "worn_before_bundle", minimum: 1265, wantProgress: true},
		{name: "source_threshold_lower", minimum: 1200, wantProgress: true},
		{name: "insufficient_points", minimum: 1266},
		{name: "final_direct_contract", direct: true, seed: []uint8{22, 79, 92}, minimum: 1265, wantProgress: true},
		{name: "other_contracts_missing", direct: true, minimum: 1265},
		{name: "proof_failure_keeps_box_ack", minimum: 1265, noPoints: true},
		{name: "inactive_training", minimum: 1265, inactive: true},
	} {
		t.Run(tc.name, func(t *testing.T) {
			ctx := context.Background()
			store, err := database.Open(ctx, database.Config{Driver: database.DriverSQLite, SQLitePath: filepath.Join(t.TempDir(), "boost.sqlite3")})
			must115(t, err)
			defer store.Close()
			account, err := store.DevelopmentAccount(ctx, "boost-contract")
			must115(t, err)
			for _, kind := range tc.seed {
				_, err = store.ActivatePremium(ctx, account, kind, 3600)
				must115(t, err)
			}
			template := uint32(10333726)
			ackName := "booster_open_ack"
			if tc.direct {
				template, ackName = 44, "contract_use_ack"
			}
			bag := inventory.Bag{Version: "ordinary-bag-v1", Gold: 123,
				Items: []inventory.BagItem{{Slot: 77, Template: template, Amount: 1}},
				Worn:  []inventory.BagEquipment{{Slot: 12, Template: 20002}},
			}
			rawState, err := inventory.SaveBag(json.RawMessage(`{"level":115,"unrelated":true}`), bag)
			must115(t, err)
			rawState, err = boostup.WriteState(rawState, boostup.State{Version: 1, Activated: !tc.inactive,
				Training: boostup.Training{Step: 1, Phase: 2, Claimed: map[byte]bool{1: true}}})
			must115(t, err)
			role, err := store.CreateCharacter(ctx, database.Character{AccountID: account, Name: "boost-contract", Request: []byte{1}, ConfigVersion: source.SaveIdentity(), State: rawState}, 1)
			must115(t, err)
			role.WireID = 93 // Must survive both the premium and mission transactions.
			catalogue := &boostup.Catalog{Town: 222, Steps: []boostup.Step{
				{Number: 1, Mission: "partset point only equip item and contract", MissionCells: []pvf.Token{
					{Type: 3, Text: "[condition]"}, {Type: 0, Value: 22}, {Type: 0, Value: 27}, {Type: 0, Value: 79}, {Type: 0, Value: 92}, {Type: 3, Text: "[/condition]"},
					{Type: 3, Text: "[condition2]"}, {Type: 0, Value: tc.minimum}, {Type: 3, Text: "[/condition2]"},
				}}, {Number: 2, Guide: "normal", Mission: "none"},
			}}
			ls := &loot.Service{Equipment: equipment, Catalog: catalog.LootCatalog{Source: source, Items: map[uint32]catalog.LootItem{}},
				BagRules: inventory.BagRules{Source: source.Checksum, Slots: map[string][2]uint16{"[booster]": {65, 120}, "[etc]": {65, 120}, "[contract]": {65, 120}}, MissingStackLimit: 1000}}
			w := &worldSession{account: account, role: role, store: store, loot: ls, boostup: catalogue, characters: &character.Service{Equipment: equipment}}
			if tc.noPoints {
				w.characters = nil
			}
			if packets := w.reconcileBoostEquipment(); len(packets) != 0 {
				t.Fatal("wearing gear alone advanced without the required contracts")
			}
			request := make([]byte, 8)
			binary.LittleEndian.PutUint16(request, 77)
			binary.LittleEndian.PutUint32(request[2:], 1)
			packets, err := w.openBoosterItem(ctx, store, nil, ls, booster, odysseyWeaponChoices{}, request, request)
			must115(t, err)
			progress := 0
			for _, p := range packets {
				if p.ID == 66 {
					t.Fatal("activation re-enabled the crash-prone notification")
				}
				if p.ID == 2638 {
					progress++
					if len(p.Payload) != 5 || p.Payload[1] != 2 {
						t.Fatal("wrong training progress", p)
					}
				}
			}
			if (progress == 1) != tc.wantProgress || progress > 1 || len(packets) == 0 || packets[len(packets)-1].Name != ackName {
				t.Fatalf("progress=%d want=%v packets=%v", progress, tc.wantProgress, packets)
			}
			state, err := boostup.ReadState(w.role.State)
			must115(t, err)
			if (state.Training.Step == 2) != tc.wantProgress || w.role.WireID != 93 {
				t.Fatal("training/actor identity mismatch", state.Training, w.role.WireID)
			}
			after, err := inventory.ReadBag(w.role.State)
			must115(t, err)
			if len(after.Items) != 0 || len(after.Worn) != 1 || after.Worn[0].Template != 20002 || after.Gold != 123 {
				t.Fatal("consumption or unrelated assets changed", after)
			}
			premiums, err := store.ActivePremiumSet(ctx, account, time.Now())
			must115(t, err)
			if !premiums[27] {
				t.Fatal("mission proof failure rolled back committed premium")
			}
			if tc.wantProgress && len(w.reconcileBoostEquipment()) != 0 {
				t.Fatal("already completed mission advanced twice")
			}
		})
	}
}
