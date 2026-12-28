package database

import (
	"context"
	"dfolan/internal/database/sqlcgen"
	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
	"encoding/json"
	"errors"
	"strings"
	"testing"
)

func TestShopVaultTransactionOptionRollbackAndReplay(t *testing.T) {
	ctx := context.Background()
	f, err := OpenTestFixture(ctx)
	if err != nil {
		t.Fatal(err)
	}
	defer f.Close()
	s := f.Storage()
	if err = s.Migrate(ctx); err != nil {
		t.Fatal(err)
	}
	account, err := s.DevelopmentAccount(ctx, "shop-vault-fixture")
	if err != nil {
		t.Fatal(err)
	}
	version := strings.Repeat("a", 64)
	state, err := inventory.SaveBag(json.RawMessage(`{"future":"keep"}`), inventory.Bag{Version: "ordinary-bag-v1"})
	if err != nil {
		t.Fatal(err)
	}
	role, err := s.CreateCharacter(ctx, Character{AccountID: account, Name: "ShopVault", ConfigVersion: version, State: state, Request: []byte{0}}, 24)
	if err != nil {
		t.Fatal(err)
	}
	if _, err = s.LoadVault(ctx, account, role.ID, 8, version); err != nil {
		t.Fatal(err)
	}
	if err = s.queries.SavePrimaryVaultItems(ctx, sqlcgen.SavePrimaryVaultItemsParams{CharacterID: role.ID, Items: json.RawMessage(`[{"slot":0,"template":81,"amount":10,"opaque":7}]`)}); err != nil {
		t.Fatal(err)
	}
	if err = s.queries.EnsureAccountVault(ctx, account); err != nil {
		t.Fatal(err)
	}
	if err = s.queries.SaveAccountVault(ctx, sqlcgen.SaveAccountVaultParams{AccountID: account, Slots: 8, Items: json.RawMessage(`[{"slot":0,"template":82,"amount":21,"opaque":8}]`)}); err != nil {
		t.Fatal(err)
	}
	service := inventory.ShopService{}
	plan := inventory.ShopBuyPlan{Materials: []inventory.MaterialCost{{Template: 81, Count: 30}}, Alternatives: map[uint32][]uint32{81: {82}}}
	purchase := func(key string, failAfterVaultSave bool) (bool, error) {
		_, _, applied, err := s.CommitAccountMaterialEventTx(ctx, account, role.ID, version, key, "shop-vault-fixture",
			func(tx *Tx, current Character, counts json.RawMessage) (json.RawMessage, json.RawMessage, error) {
				var next, updated json.RawMessage
				err := tx.WithShopVaults(ctx, func(vaults inventory.ShopVaults) (inventory.ShopVaults, error) {
					var result inventory.ShopVaults
					var err error
					next, updated, result, _, err = service.ApplyBuyMaterialsWithVaults(inventory.Role{State: current.State}, counts, vaults, protocol.BuyItemRequest{Template: 99, Count: 1}, plan, 1)
					return result, err
				})
				if err != nil {
					return nil, nil, err
				}
				if failAfterVaultSave {
					return nil, nil, errors.New("injected failure after vault writes")
				}
				return next, updated, nil
			})
		return applied, err
	}
	if applied, err := purchase("disabled", false); err == nil || applied {
		t.Fatal("missing option allowed vault payment")
	}
	if err := s.SaveCharacterUnifiedOptions(ctx, account, role.ID, []UnifiedOptionEntry{{Position: 152, Value: 1}}); err != nil {
		t.Fatal(err)
	}
	if applied, err := purchase("rollback", true); err == nil || applied {
		t.Fatal("injected failure committed")
	}
	personal, err := s.PersonalVaults(ctx, account, role.ID)
	if err != nil || !strings.Contains(string(personal[0].Items), `"amount":10`) {
		t.Fatalf("personal debit survived rollback: %+v %v", personal, err)
	}
	shared, err := s.LoadAccountVault(ctx, account, role.ID)
	if err != nil || !strings.Contains(string(shared.Items), `"amount":21`) {
		t.Fatalf("shared debit survived rollback: %+v %v", shared, err)
	}
	if applied, err := purchase("success", false); err != nil || !applied {
		t.Fatalf("purchase: %v %v", applied, err)
	}
	if applied, err := purchase("success", false); err != nil || applied {
		t.Fatalf("replay: %v %v", applied, err)
	}
	shared, err = s.LoadAccountVault(ctx, account, role.ID)
	if err != nil || !strings.Contains(string(shared.Items), `"amount":1`) || !strings.Contains(string(shared.Items), `"opaque":8`) {
		t.Fatalf("shared remainder: %+v %v", shared, err)
	}
	roles, err := s.Characters(ctx, account)
	if err != nil || len(roles) != 1 {
		t.Fatal(err)
	}
	bag, err := inventory.ReadBag(roles[0].State)
	if err != nil || len(bag.Items) != 1 || bag.Items[0].Template != 99 || bag.Items[0].Amount != 1 {
		t.Fatalf("purchase/replay output: %+v %v", bag, err)
	}
}
