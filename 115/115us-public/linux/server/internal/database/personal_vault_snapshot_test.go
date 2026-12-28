package database

import (
	"bytes"
	"context"
	"dfolan/internal/database/sqlcgen"
	"encoding/json"
	"strings"
	"testing"
)

func TestPersonalVaultSnapshotOwnershipAndMissingRows(t *testing.T) {
	s := openContractSQLite(t)
	ctx := context.Background()
	account, err := s.DevelopmentAccount(ctx, "buff-vault-owner")
	if err != nil {
		t.Fatal(err)
	}
	other, err := s.DevelopmentAccount(ctx, "buff-vault-other")
	if err != nil {
		t.Fatal(err)
	}
	version := strings.Repeat("a", 64)
	role, err := s.CreateCharacter(ctx, Character{AccountID: account, Name: "buffvault", ConfigVersion: version, State: json.RawMessage(`{"level":10}`), Request: []byte{0}}, 24)
	if err != nil {
		t.Fatal(err)
	}
	empty, err := s.PersonalVaults(ctx, account, role.ID)
	if err != nil || empty[0].Slots != 0 || empty[1].Slots != 0 {
		t.Fatal("missing vault failed or initialized", err)
	}
	if _, err = s.PersonalVaults(ctx, other, role.ID); err == nil {
		t.Fatal("foreign character accepted")
	}
	for _, space := range []byte{2, 45} {
		if _, err = s.LoadVault(ctx, account, role.ID, 8, version, space); err != nil {
			t.Fatal(err)
		}
	}
	first, second := json.RawMessage(`[{"slot":0,"template":100,"amount":1}]`), json.RawMessage(`[{"slot":1,"template":101,"amount":1}]`)
	if err = s.queries.SavePrimaryVaultItems(ctx, sqlcgen.SavePrimaryVaultItemsParams{CharacterID: role.ID, Items: first}); err != nil {
		t.Fatal(err)
	}
	if err = s.queries.SaveSecondaryVaultItems(ctx, sqlcgen.SaveSecondaryVaultItemsParams{CharacterID: role.ID, Items: second}); err != nil {
		t.Fatal(err)
	}
	for i := 0; i < 2; i++ {
		got, e := s.PersonalVaults(ctx, account, role.ID)
		if e != nil || !bytes.Equal(got[0].Items, first) || !bytes.Equal(got[1].Items, second) {
			t.Fatal("snapshot crossed or changed personal vaults", e)
		}
	}
}
