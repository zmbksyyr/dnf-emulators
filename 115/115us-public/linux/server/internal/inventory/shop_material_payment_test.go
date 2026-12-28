package inventory

import (
	"dfolan/internal/game/protocol"
	"encoding/json"
	"math"
	"reflect"
	"strings"
	"testing"
)

func TestShopMaterialPaymentAcrossVaultsAndAlternatives(t *testing.T) {
	b := Bag{Gold: 3, Items: []BagItem{{Slot: 121, Template: 81, Amount: 2}, {Slot: 122, Template: 82, Amount: 4}}}
	m, err := ReadAccountMaterials(nil)
	if err != nil {
		t.Fatal(err)
	}
	v := ShopVaults{Enabled: true,
		Personal: [2]VaultState{
			{Slots: 8, Items: json.RawMessage(`[{"slot":0,"template":81,"amount":3,"future":"keep"}]`)},
			{Slots: 8, Items: json.RawMessage(`[{"slot":1,"template":81,"amount":4}]`)},
		},
		Shared: AccountVaultState{Slots: 8, Gold: 8, Items: json.RawMessage(`[{"slot":2,"template":81,"amount":5},{"slot":3,"template":82,"amount":20,"future":"keep"}]`)},
	}
	before, _ := json.Marshal(v)
	next, _, vaults, err := payShopMaterials(b, m, v, []MaterialCost{{81, 20}, {0, 7}}, map[uint32][]uint32{81: {82}}, 1)
	if err != nil {
		t.Fatal(err)
	}
	if len(next.Items) != 0 || next.Gold != 0 || vaults.Shared.Gold != 4 {
		t.Fatalf("payment: %+v %+v", next, vaults)
	}
	var rows []VaultItem
	if err := json.Unmarshal(vaults.Shared.Items, &rows); err != nil {
		t.Fatal(err)
	}
	if len(rows) != 1 || rows[0].Template != 82 || rows[0].Amount != 18 || !strings.Contains(string(vaults.Shared.Items), `"future":"keep"`) {
		t.Fatalf("shared remainder/metadata: %s", vaults.Shared.Items)
	}
	after, _ := json.Marshal(v)
	if string(before) != string(after) || b.Items[0].Amount != 2 || b.Items[1].Amount != 4 {
		t.Fatal("mutated caller inputs")
	}
	if _, _, _, err := payShopMaterials(b, m, ShopVaults{Shared: v.Shared}, []MaterialCost{{81, 20}}, map[uint32][]uint32{81: {82}}, 1); err == nil {
		t.Fatal("unchecked vault option spent vault materials")
	}
}

func TestShopMaterialPaymentRollbackOverlappingCosts(t *testing.T) {
	m, err := ReadAccountMaterials(nil)
	if err != nil {
		t.Fatal(err)
	}
	b := Bag{Items: []BagItem{{Slot: 121, Template: 82, Amount: 6}}}
	v := ShopVaults{Enabled: true, Shared: AccountVaultState{Items: json.RawMessage(`[]`)}}
	for _, costs := range [][]MaterialCost{{{81, 2}, {82, 2}}, {{81, math.MaxUint32}}} {
		next, store, vaults, err := payShopMaterials(b, m, v, costs, map[uint32][]uint32{81: {82}}, 2)
		if err == nil || !reflect.DeepEqual(next, b) || !reflect.DeepEqual(store, m) || !reflect.DeepEqual(vaults, v) {
			t.Fatalf("failed purchase changed inputs: %+v %v", next, err)
		}
	}
}

func TestShopPurchaseFullBagRollsBackAndPreservesOpaqueRows(t *testing.T) {
	s := ShopService{BagRules: BagRules{}}
	raw := json.RawMessage(`{"future":"keep","inventory":{"version":"ordinary-bag-v1","gold":0,"items":[{"Slot":121,"Template":82,"Amount":601,"future":"keep"}],"future_inventory":17}}`)
	plan := ShopBuyPlan{Materials: []MaterialCost{{81, 300}}, Alternatives: map[uint32][]uint32{81: {82}}, StackableType: "[throw]"}
	v := ShopVaults{Enabled: true, Shared: AccountVaultState{Items: json.RawMessage(`[]`)}}
	state, _, _, receipt, err := s.ApplyBuyMaterialsWithVaults(Role{State: raw}, nil, v, protocol.BuyItemRequest{Template: 99, Count: 1}, plan, 1)
	if err != nil {
		t.Fatal(err)
	}
	bag, err := ReadBag(state)
	if err != nil {
		t.Fatal(err)
	}
	foundMaterial, foundProduct := false, false
	for _, item := range bag.Items {
		foundMaterial = foundMaterial || (item.Template == 82 && item.Amount == 301)
		foundProduct = foundProduct || (item.Template == 99 && item.Amount == 1)
	}
	if !foundMaterial || !foundProduct || receipt.Template != 99 || !strings.Contains(string(state), `"future_inventory":17`) || strings.Count(string(state), `"future":"keep"`) != 2 {
		t.Fatalf("lost purchase or opaque fields: %s", state)
	}
	// Fill every output slot; material availability must not cause a debit.
	b, _ := ReadBag(raw)
	for slot := uint16(65); slot <= 120; slot++ {
		b.Items = append(b.Items, BagItem{Slot: slot, Template: 77, Amount: 1})
	}
	full, err := SaveBag(raw, b)
	if err != nil {
		t.Fatal(err)
	}
	state, counts, returned, _, err := s.ApplyBuyMaterialsWithVaults(Role{State: full}, nil, v, protocol.BuyItemRequest{Template: 99, Count: 1}, plan, 2)
	if err == nil || state != nil || counts != nil || !reflect.DeepEqual(returned, v) {
		t.Fatal("full bag committed payment")
	}
}
