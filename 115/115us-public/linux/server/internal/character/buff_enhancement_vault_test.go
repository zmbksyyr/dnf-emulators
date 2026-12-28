package character

import (
	"bytes"
	"context"
	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
	"errors"
	"testing"
)

type buffVaultFixtureStore struct {
	Store
	vaults             [2]inventory.VaultState
	account, character int64
	err                error
	calls              int
}

func (s *buffVaultFixtureStore) PersonalVaults(_ context.Context, account, character int64) ([2]inventory.VaultState, error) {
	s.account, s.character = account, character
	s.calls++
	return s.vaults, s.err
}

func TestBuffEnhancementPersonalVaultLifecycle(t *testing.T) {
	s, role := buffFixture(t)
	var err error
	role.State, err = s.applyBuffEnhancement(role, protocol.BuffEnhancementRequest{Skill: 306, Kind: 13, List: 0, Slot: 57})
	if err != nil {
		t.Fatal(err)
	}
	store := &buffVaultFixtureStore{}
	s.Store = store
	bag, err := inventory.ReadBag(role.State)
	if err != nil {
		t.Fatal(err)
	}
	original := bag.Equipment[0]
	rules := inventory.BagRules{EquipmentSlots: [2]uint16{9, 56}}
	// Use the real deposit/withdraw code so preserved instance metadata is
	// exercised, including the old bag slot inside the vault equipment.
	bag, primary, _, err := inventory.MoveVaultItem(bag, inventory.Vault{Slots: 8}, rules, protocol.ItemMoveRequest{SourceList: 0, SourceSlot: 57, DestinationList: 2, DestinationSlot: 5, Count: 1})
	if err != nil {
		t.Fatal(err)
	}
	secondary := inventory.Vault{Slots: 8}
	save := func() {
		t.Helper()
		role.State, err = inventory.SaveBag(role.State, bag)
		if err != nil {
			t.Fatal(err)
		}
		for i, v := range []inventory.Vault{primary, secondary} {
			raw, e := inventory.SaveVault(v)
			if e != nil {
				t.Fatal(e)
			}
			store.vaults[i] = inventory.VaultState{Slots: v.Slots, Items: raw}
		}
	}
	check := func(list byte, slot uint16, exists bool) {
		t.Helper()
		save()
		before := append([]byte(nil), role.State...)
		want := []byte{0x32, 1, 0}
		if exists {
			want = []byte{0x32, 1, 1, 1, 13, list, byte(slot), byte(slot >> 8)}
		}
		for n := 0; n < 2; n++ { // Repeat restoration as on entry/scene changes.
			got, e := s.BuffEnhancementRestore(role)
			if e != nil || !bytes.Equal(got, want) {
				t.Fatalf("restore %x want %x: %v", got, want, e)
			}
		}
		if !bytes.Equal(before, role.State) || store.account != role.AccountID || store.character != role.ID {
			t.Fatal("restore changed save or lost ownership")
		}
	}
	check(2, 5, true)
	primary = inventory.SortVaultSpace(primary)
	check(2, 0, true)
	primary, secondary, _, err = inventory.MoveVaultCross(primary, secondary, 1000, protocol.ItemMoveRequest{SourceList: 2, SourceSlot: 0, SourceItem: original.Template, DestinationList: 45, DestinationSlot: 3, Count: 1})
	if err != nil {
		t.Fatal(err)
	}
	check(45, 3, true)
	// Ambiguity across the bag and vault must not silently pick one copy.
	bag.Equipment = []inventory.BagEquipment{original}
	check(0, 0, false)
	bag.Equipment = nil
	bag, secondary, _, err = inventory.MoveVaultItem(bag, secondary, rules, protocol.ItemMoveRequest{SourceList: 2, SourceSlot: 3, DestinationList: 0, DestinationSlot: 9, Count: 1})
	if err != nil {
		t.Fatal(err)
	}
	check(0, 9, true)
	bag.Equipment = nil // Sold/deleted/transferred out of character ownership.
	check(0, 0, false)
	bag.Equipment = []inventory.BagEquipment{{Slot: 9, Template: 101}}
	check(0, 0, false)
}

func TestBuffEnhancementPersonalVaultFailuresPreserveRegistration(t *testing.T) {
	s, role := buffFixture(t)
	store := &buffVaultFixtureStore{err: errors.New("vault unavailable")}
	s.Store = store
	if _, err := s.BuffEnhancementRestore(role); err != nil || store.calls != 0 {
		t.Fatal("empty legacy registration queried vault", err)
	}
	var err error
	role.State, err = s.applyBuffEnhancement(role, protocol.BuffEnhancementRequest{Skill: 306, Kind: 13, List: 0, Slot: 57})
	if err != nil {
		t.Fatal(err)
	}
	before := append([]byte(nil), role.State...)
	if _, err = s.BuffEnhancementRestore(role); err == nil {
		t.Fatal("storage error hidden")
	}
	store.err = nil
	store.vaults[0] = inventory.VaultState{Slots: 8, Items: []byte(`[{"slot":9,"template":100,"is_equip":true}]`)}
	if _, err = s.BuffEnhancementRestore(role); err == nil {
		t.Fatal("out-of-range vault accepted")
	}
	store.vaults = [2]inventory.VaultState{}
	got, err := s.BuffEnhancementRestore(role)
	if err != nil || !bytes.Equal(got, []byte{0x32, 1, 1, 1, 13, 0, 57, 0}) {
		t.Fatal("missing legacy vault lost bag registration", err)
	}
	if !bytes.Equal(before, role.State) {
		t.Fatal("failure rewrote saved registration")
	}
}
