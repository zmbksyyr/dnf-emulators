package main

import (
	"context"
	"dfolan/internal/catalog"
	"dfolan/internal/catalog/pvf"
	"dfolan/internal/database"
	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
	"dfolan/internal/workflow"
	"encoding/json"
	"testing"
	"time"
)

const shopGrantBox uint32 = 10327352

func shopGrantService(t *testing.T, ctx context.Context, store *database.Store, source string) (*workflow.ShopService, database.Character) {
	t.Helper()
	price, err := catalog.ShopPriceFromScript([]pvf.Token{{Type: 3, Text: "[price]"}, {Type: 0, Value: 200}})
	if err != nil {
		t.Fatal(err)
	}
	account, err := store.DevelopmentAccount(ctx, "shop-grant-flow")
	if err != nil {
		t.Fatal(err)
	}
	state, err := inventory.SaveBag(json.RawMessage(`{"level":1}`), inventory.Bag{Version: "ordinary-bag-v1", Gold: 100000})
	if err != nil {
		t.Fatal(err)
	}
	role, err := store.CreateCharacter(ctx, database.Character{
		AccountID:     account,
		Name:          "ShopGrant",
		Request:       []byte{},
		ConfigVersion: (pvf.ArchiveSnapshot{Checksum: source}).SaveIdentity(),
		State:         state,
	}, 24)
	if err != nil {
		t.Fatal(err)
	}
	itemMaterials, err := catalog.RestoreItemMaterials(source, []catalog.ItemMaterialEntry{{Template: 999999, Materials: []catalog.ItemMaterialCost{{Template: 1, Count: 1}}}})
	if err != nil {
		t.Fatal(err)
	}
	service := &workflow.ShopService{
		Store:   store,
		Economy: &catalog.ActivityEconomy{ShopGrantTracked: []uint32{shopGrantBox}},
		ShopService: inventory.ShopService{
			Catalog: catalog.LootCatalog{
				Source: pvf.ArchiveSnapshot{Checksum: source},
				Items:  map[uint32]catalog.LootItem{shopGrantBox: {ID: shopGrantBox, Kind: "stackable", StackableType: "[booster]"}},
			},
			EventModel: "shop-grant-flow-v1",
			BagRules: inventory.BagRules{
				MissingStackLimit: 1000,
				EquipmentSlots:    [2]uint16{9, 64},
				Slots:             map[string][2]uint16{"[booster]": {65, 120}, "[material]": {121, 176}},
			},
			Prices:        &catalog.ShopPrices{Source: source, Items: map[uint32]catalog.ShopPrice{shopGrantBox: price}},
			ItemMaterials: itemMaterials,
		},
	}
	return service, role
}

// 买 1 件登记 1，买 3 件一次登记 3；失败购买不落额度（限购与台账同事务）。
func TestShopBuyRegistersGrantLedger(t *testing.T) {
	ctx, cancel := context.WithTimeout(context.Background(), 45*time.Second)
	defer cancel()
	fixture, err := database.OpenTestFixture(ctx)
	if err != nil {
		t.Fatal(err)
	}
	defer fixture.Close()
	store := fixture.Storage()
	for _, f := range []func(context.Context) error{store.Migrate, store.MigrateCharacterEvents} {
		if err = f(ctx); err != nil {
			t.Fatal(err)
		}
	}
	const source = "7ef2db59331f7e5b18b2f250b8b907526bf2c94b17a7312036cf599644d88e80"
	service, role := shopGrantService(t, ctx, store, source)

	role, _, applied, err := service.Buy(ctx, role, protocol.BuyItemRequest{Template: shopGrantBox, Count: 1, NpcID: 466})
	if err != nil || !applied {
		t.Fatalf("buy 1: applied=%v err=%v", applied, err)
	}
	if remaining, err := store.ShopGrantRemaining(ctx, role.ID, shopGrantBox); err != nil || remaining != 1 {
		t.Fatalf("after buy 1: remaining=%d err=%v", remaining, err)
	}

	role, _, applied, err = service.Buy(ctx, role, protocol.BuyItemRequest{Template: shopGrantBox, Count: 3, NpcID: 466})
	if err != nil || !applied {
		t.Fatalf("buy 3: applied=%v err=%v", applied, err)
	}
	if remaining, err := store.ShopGrantRemaining(ctx, role.ID, shopGrantBox); err != nil || remaining != 4 {
		t.Fatalf("after buy 3: remaining=%d err=%v", remaining, err)
	}

	// 金币不够：整笔失败，台账不能多记。
	if _, _, applied, err = service.Buy(ctx, role, protocol.BuyItemRequest{Template: shopGrantBox, Count: 1000, NpcID: 466}); err == nil || applied {
		t.Fatalf("expected the overspend buy to fail: applied=%v err=%v", applied, err)
	}
	if remaining, err := store.ShopGrantRemaining(ctx, role.ID, shopGrantBox); err != nil || remaining != 4 {
		t.Fatalf("failed buy changed the ledger: remaining=%d err=%v", remaining, err)
	}
}

// 买来的装备自选盒开箱后：装备带 source_shop，台账 remaining 归零；
// 没有额度的同模板盒子开箱不标记（少给不套利，不加 token）。
func TestBoosterOpenMarksOnlyGrantedEquipment(t *testing.T) {
	ctx, cancel := context.WithTimeout(context.Background(), 60*time.Second)
	defer cancel()
	fixture, err := database.OpenTestFixture(ctx)
	if err != nil {
		t.Fatal(err)
	}
	defer fixture.Close()
	store := fixture.Storage()
	if err = store.Migrate(ctx); err != nil {
		t.Fatal(err)
	}
	if err = store.MigrateCharacterEvents(ctx); err != nil {
		t.Fatal(err)
	}

	boxes := loadSelectionBoxesForTest(t)
	boxTemplate, category, picked := firstSelectionBox(t, boxes)
	// 台账以「实际开箱的容器模板」为键：开箱侧只按 remaining>0 判定，
	// 与购买侧写入的模板号必须一致。
	seedTemplate := boxTemplate

	makeRole := func(name string) database.Character {
		t.Helper()
		state, e := inventory.SaveBag(json.RawMessage(`{"level":1}`), inventory.Bag{Version: "ordinary-bag-v1", Items: []inventory.BagItem{{Slot: 65, Template: boxTemplate, Amount: 1}}})
		if e != nil {
			t.Fatal(e)
		}
		account, e := store.DevelopmentAccount(ctx, "booster-grant-"+name)
		if e != nil {
			t.Fatal(e)
		}
		role, e := store.CreateCharacter(ctx, database.Character{
			AccountID:     account,
			Name:          "BoosterGrant" + name,
			Request:       []byte{},
			ConfigVersion: boxes.Source.SaveIdentity(),
			State:         state,
		}, 24)
		if e != nil {
			t.Fatal(e)
		}
		return role
	}
	seed := func(role database.Character, count uint32, key string) {
		t.Helper()
		_, _, e := store.CommitCharacterEventTx(ctx, role.AccountID, role.ID, role.ConfigVersion, key, "shop-grant-v1",
			func(tx *database.Tx, current database.Character) (json.RawMessage, json.RawMessage, error) {
				if e := tx.AddShopGrant(ctx, seedTemplate, count); e != nil {
					return nil, nil, e
				}
				return current.State, json.RawMessage(`{}`), nil
			})
		if e != nil {
			t.Fatal(e)
		}
	}

	wear := equipmentFixtureFor(t, picked)
	req := selectionBoxRequest(65, category, picked)

	granted := makeRole("Granted")
	seed(granted, 1, "seed-granted")
	w := &worldSession{role: granted, selectionBoxes: boxes}
	if _, err = w.openBoosterItem(ctx, store, wear, nil, nil, odysseyWeaponChoices{}, req, req); err != nil {
		t.Fatal("open granted box:", err)
	}
	bag, err := inventory.ReadBag(w.role.State)
	if err != nil {
		t.Fatal(err)
	}
	marked := false
	for _, eq := range bag.Equipment {
		if eq.Template == picked {
			marked = eq.SourceShop
		}
	}
	if !marked {
		t.Fatalf("shop-granted equipment was not marked: %+v", bag.Equipment)
	}
	if remaining, err := store.ShopGrantRemaining(ctx, granted.ID, seedTemplate); err != nil || remaining != 0 {
		t.Fatalf("grant not consumed: remaining=%d err=%v", remaining, err)
	}

	plain := makeRole("Plain")
	w = &worldSession{role: plain, selectionBoxes: boxes}
	if _, err = w.openBoosterItem(ctx, store, wear, nil, nil, odysseyWeaponChoices{}, req, req); err != nil {
		t.Fatal("open plain box:", err)
	}
	bag, err = inventory.ReadBag(w.role.State)
	if err != nil {
		t.Fatal(err)
	}
	for _, eq := range bag.Equipment {
		if eq.Template == picked && eq.SourceShop {
			t.Fatalf("equipment without a grant must stay unmarked: %+v", bag.Equipment)
		}
	}
}
