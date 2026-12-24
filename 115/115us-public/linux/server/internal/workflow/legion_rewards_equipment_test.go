package workflow

import (
	"context"
	"dfolan/internal/catalog/pvf"
	"dfolan/internal/inventory"
	"strings"
	"testing"
	"time"
)

func legionEquipmentRewardFixture(t *testing.T) *inventory.EquipmentCatalog {
	t.Helper()
	hash := strings.Repeat("a", 64)
	c, err := inventory.NewEquipmentCatalog(inventory.EquipmentCatalog{
		Source: pvf.ArchiveSnapshot{Checksum: hash},
		Rows: []inventory.EquipmentDefinition{{ID: 21, Path: "equipment/fixture.equ", SHA256: hash,
			Fields: map[string][]pvf.Token{
				"[equipment type]": {{Type: 6, Text: "[weapon]"}},
				"[rarity]":         {{Type: 0, Value: 4}},
				"[durability]":     {{Type: 0, Value: 50}},
			}}},
	}, hash)
	if err != nil {
		t.Fatal(err)
	}
	return c
}

func TestLegionRewardsEquipmentAbsentFromLootIndex(t *testing.T) {
	s, store, rules := legionRewardFixture()
	delete(s.Awarder.Catalog.Items, 21)
	s.Awarder.Equipment = legionEquipmentRewardFixture(t)
	s.Awarder.Rules.EquipmentSlots = [2]uint16{9, 24}
	ctx := context.Background()
	role, plan, err := s.Freeze(ctx, store.role, rules, "equipment", time.Now())
	if err != nil || len(plan.Basic) != 1 || plan.Basic[0].Template != 21 {
		t.Fatal("source equipment rejected before freeze", plan, err)
	}
	paid, _, err := s.Claim(ctx, role, plan.Run)
	if err != nil {
		t.Fatal(err)
	}
	bag, err := inventory.ReadBag(paid.State)
	if err != nil || len(bag.Equipment) != 8 || len(bag.Items) != 1 || bag.Items[0].Amount != 3 {
		t.Fatal("mixed equipment/material rewards were not granted", bag, err)
	}
	again, _, err := s.Claim(ctx, paid, plan.Run)
	if err != nil || string(again.State) != string(paid.State) {
		t.Fatal("equipment replay changed inventory", err)
	}
}

func TestLegionRewardsInvalidProductPreservesState(t *testing.T) {
	for _, mode := range []string{"missing", "foreign", "invalid", "virtual"} {
		t.Run(mode, func(t *testing.T) {
			s, store, rules := legionRewardFixture()
			if mode == "virtual" {
				item := s.Awarder.Catalog.Items[21]
				item.StackableType = "[virtual]"
				s.Awarder.Catalog.Items[21] = item
			} else {
				delete(s.Awarder.Catalog.Items, 21)
				if mode != "missing" {
					s.Awarder.Equipment = legionEquipmentRewardFixture(t)
					if mode == "foreign" {
						s.Awarder.Equipment.Source.Checksum = strings.Repeat("b", 64)
					} else {
						delete(s.Awarder.Equipment.Rows[0].Fields, "[durability]")
					}
				}
			}
			before := string(store.role.State)
			_, _, err := s.Freeze(context.Background(), store.role, rules, "invalid", time.Now())
			if err == nil || !strings.Contains(err.Error(), "product 21:") {
				t.Fatal("invalid product accepted or template omitted", err)
			}
			if before != string(store.role.State) || len(store.receipts) != 0 {
				t.Fatal("failed validation consumed reward quota")
			}
		})
	}
}
