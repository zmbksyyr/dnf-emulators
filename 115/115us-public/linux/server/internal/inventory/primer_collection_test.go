package inventory

import (
	"bytes"
	"dfolan/internal/catalog"
	"dfolan/internal/catalog/pvf"
	"dfolan/internal/game/protocol"
	"encoding/json"
	"strings"
	"testing"
)

func collectionFixture(t *testing.T) (*ItemService, Role, json.RawMessage, AccountVaultState) {
	t.Helper()
	source := pvf.ArchiveSnapshot{Checksum: strings.Repeat("a", 64)}
	gear, err := NewEquipmentCatalog(EquipmentCatalog{Source: source, Rows: []EquipmentDefinition{{ID: 101, Path: "test.equ", SHA256: strings.Repeat("b", 64), Fields: map[string][]pvf.Token{
		"[rarity]": {{Type: 0, Value: 4}}, "[equipment type]": {{Type: 6, Text: "[primer]"}},
	}}}}, source.Checksum)
	if err != nil {
		t.Fatal(err)
	}
	options := []catalog.TransformPaymentOption{{Number: 2, Gold: 10, Items: []catalog.TransformMaterial{{Template: 3037, Count: 3}, {Template: 777, Count: 2}}}}
	rules := &catalog.PrimerCollectionRules{Source: source, Maximum: 100, ExchangeTake: 7, ExchangeGive: 3, ExchangeOptions: options,
		Craft: map[string]catalog.PrimerCollectionCraft{"epic": {Pieces: 11, Options: options}}, Disjoint: map[string]uint32{"epic": 13},
		Groups: []catalog.PrimerCollectionGroup{{Piece: 501, Items: []uint32{101}, CraftItems: []uint32{101}}, {Piece: 502}},
	}
	transform := &catalog.EquipmentTransformSystem{Source: source, PrimerRefund: []catalog.TransformRefundRow{{Rarity: "epic", Branch: 0, Items: []catalog.TransformMaterial{{Template: 10415190, Count: 30}}}}}
	s := &ItemService{Catalog: catalog.LootCatalog{Source: source}, Equipment: gear, PrimerCollection: rules, Transform: transform, BagRules: BagRules{Source: source.Checksum, EquipmentSlots: [2]uint16{9, 10}, Slots: map[string][2]uint16{"[material]": {121, 125}}}}
	state, err := SaveBag(json.RawMessage(`{"opaque":{"keep":23}}`), Bag{Version: "ordinary-bag-v1", Gold: 4, Items: []BagItem{{Slot: 121, Template: 777, Amount: 20}}})
	if err != nil {
		t.Fatal(err)
	}
	state, err = SavePrimerCollection(state, PrimerCollection{Version: 1, Counts: map[uint32]uint32{501: 70, 502: 1}})
	if err != nil {
		t.Fatal(err)
	}
	m, _, err := NewAccountMaterials().Add(3037, 30)
	if err != nil {
		t.Fatal(err)
	}
	raw, err := m.Save()
	if err != nil {
		t.Fatal(err)
	}
	return s, Role{ConfigVersion: source.SaveIdentity(), State: state}, raw, AccountVaultState{Slots: 8, Gold: 100, Items: json.RawMessage(`[]`)}
}

func TestPrimerCollectionLegacyAndUnknownState(t *testing.T) {
	c, err := ReadPrimerCollection(json.RawMessage(`{"future":7}`))
	if err != nil || len(c.Counts) != 0 || c.Sequence != 0 {
		t.Fatalf("legacy: %+v %v", c, err)
	}
	state := json.RawMessage(`{"future":7,"primer_collection":{"version":1,"counts":{"501":3},"future_field":17}}`)
	c, err = ReadPrimerCollection(state)
	if err != nil {
		t.Fatal(err)
	}
	next, err := c.Add(501, 2, 10)
	if err != nil || c.Counts[501] != 3 {
		t.Fatal("add mutated input")
	}
	raw, err := SavePrimerCollection(state, next)
	if err != nil || !bytes.Contains(raw, []byte(`"future_field":17`)) || !bytes.Contains(raw, []byte(`"future":7`)) {
		t.Fatalf("extension lost: %s %v", raw, err)
	}
	for _, invalid := range []string{`null`, `{"primer_collection":null}`, `{"primer_collection":{"version":2,"counts":{}}}`, `{"primer_collection":{"version":1,"counts":{"501":-1}}}`} {
		if _, err := ReadPrimerCollection(json.RawMessage(invalid)); err == nil {
			t.Fatalf("accepted %s", invalid)
		}
	}
}

func TestPrimerCollectionCraftAndExchangeSourceCosts(t *testing.T) {
	s, role, account, vault := collectionFixture(t)
	state, raw, nextVault, err := s.PreparePrimerCollection(role, account, vault, PrimerCollectionAction{Template: 101, Option: 2}, 0)
	if err != nil {
		t.Fatal(err)
	}
	bag, _ := ReadBag(state)
	c, _ := ReadPrimerCollection(state)
	m, _ := ReadAccountMaterials(raw)
	if len(bag.Equipment) != 1 || bag.Equipment[0].Template != 101 || c.Counts[501] != 59 || c.Sequence != 1 || bag.Gold != 0 || nextVault.Gold != 94 || m.Count(3037) != 27 || bag.Items[0].Amount != 18 {
		t.Fatalf("craft: %+v %+v %+v %+v", bag, c, m, nextVault)
	}
	if !bytes.Contains(state, []byte(`"keep":23`)) {
		t.Fatal("unknown fields lost")
	}
	state, raw, nextVault, err = s.PreparePrimerCollection(role, account, vault, PrimerCollectionAction{From: 501, To: 502, Batches: 2, Option: 2}, 0)
	if err != nil {
		t.Fatal(err)
	}
	c, _ = ReadPrimerCollection(state)
	m, _ = ReadAccountMaterials(raw)
	if c.Counts[501] != 56 || c.Counts[502] != 7 || m.Count(3037) != 24 || nextVault.Gold != 84 {
		t.Fatalf("exchange: %+v %+v %+v", c, m, nextVault)
	}
	role.State = state
	if _, _, _, err = s.PreparePrimerCollection(role, raw, nextVault, PrimerCollectionAction{Template: 101, Option: 2}, 0); err == nil {
		t.Fatal("stale sequence accepted")
	}
}

func TestPrimerCollectionRefusalLeavesInputsUntouched(t *testing.T) {
	for _, name := range []string{"pieces", "materials", "gold", "full", "option", "target", "same-group", "overflow", "zero", "source"} {
		t.Run(name, func(t *testing.T) {
			s, role, account, vault := collectionFixture(t)
			action := PrimerCollectionAction{Template: 101, Option: 2}
			bag, _ := ReadBag(role.State)
			switch name {
			case "pieces":
				s.PrimerCollection.Craft["epic"] = catalog.PrimerCollectionCraft{Pieces: 80}
			case "materials":
				bag.Items = nil
			case "gold":
				vault.Gold = 0
			case "full":
				bag.Equipment = []BagEquipment{{Slot: 9, Template: 101}, {Slot: 10, Template: 101}}
			case "option":
				action.Option = 1
			case "target":
				action.Template = 102
			case "same-group":
				action = PrimerCollectionAction{From: 501, To: 501, Batches: 1, Option: 2}
			case "overflow":
				s.PrimerCollection.ExchangeGive = 100
				action = PrimerCollectionAction{From: 501, To: 502, Batches: 1, Option: 2}
			case "zero":
				action = PrimerCollectionAction{From: 501, To: 502, Option: 2}
			case "source":
				s.PrimerCollection.Source.Checksum = strings.Repeat("b", 64)
			}
			var err error
			role.State, err = SaveBag(role.State, bag)
			if err != nil {
				t.Fatal(err)
			}
			before, beforeAccount := append([]byte(nil), role.State...), append([]byte(nil), account...)
			state, raw, _, err := s.PreparePrimerCollection(role, account, vault, action, 0)
			if err == nil || state != nil || raw != nil || !bytes.Equal(role.State, before) || !bytes.Equal(account, beforeAccount) {
				t.Fatalf("non-atomic refusal: %s %s %v", state, raw, err)
			}
		})
	}
}

func TestPrimerCollectionDisjointAtomicAndCap(t *testing.T) {
	s, role, _, _ := collectionFixture(t)
	if unchanged, changed, err := s.addDisjointPrimerPieces(role.State, map[uint16]uint32{9: 999}, []uint16{9}); err != nil || changed || !bytes.Equal(unchanged, role.State) {
		t.Fatalf("ordinary legacy disjoint fallback changed: %v", err)
	}
	bag, _ := ReadBag(role.State)
	bag.Equipment = []BagEquipment{{Slot: 9, Template: 101}}
	var err error
	role.State, err = SaveBag(role.State, bag)
	if err != nil {
		t.Fatal(err)
	}
	r := protocol.DisjointItemRequest{ToolSlot: 0xffff, Items: []protocol.DisjointItemEntry{{Slot: 9, Template: 101}}}
	plan, err := s.PlanDisjoint(role, r)
	if err != nil {
		t.Fatal(err)
	}
	state, receipt, err := s.PrepareDisjoint(role, r, plan)
	if err != nil {
		t.Fatal(err)
	}
	c, _ := ReadPrimerCollection(state)
	after, _ := ReadBag(state)
	var result DisjointReceipt
	if err = json.Unmarshal(receipt, &result); err != nil {
		t.Fatal(err)
	}
	if c.Counts[501] != 83 || len(after.Equipment) != 0 || !result.PrimerPiecesChanged || len(result.Rewards) != 1 || result.Rewards[0].Template != 10415190 || result.Rewards[0].Count != 30 {
		t.Fatalf("disjoint: %+v %+v %+v", c, after, result)
	}
	s.PrimerCollection.Maximum = 80
	if state, _, err = s.PrepareDisjoint(role, r, plan); err == nil || state != nil {
		t.Fatal("overflow deleted equipment")
	}
	s.PrimerCollection = nil
	if state, _, err = s.PrepareDisjoint(role, r, plan); err == nil || state != nil {
		t.Fatal("missing rules deleted primer")
	}
}
