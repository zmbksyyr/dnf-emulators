package inventory

import (
	"dfolan/internal/catalog"
	"reflect"
	"testing"
)

func TestDungeonEntryPaymentAtomicSplitAndExpired(t *testing.T) {
	b := Bag{Items: []BagItem{{Slot: 100, Template: 500, Amount: 1}, {Slot: 101, Template: 500, Amount: 2}, {Slot: 102, Template: 600, Amount: 750}}}
	costs := []catalog.DungeonEntryCost{{Template: 500, Count: 3, Consume: true}, {Template: 600, Count: 751, Consume: true}}
	original := append([]BagItem(nil), b.Items...)
	got, _, err := PayDungeonEntry(b, NewAccountMaterials(), costs, nil, 1900000000)
	if err == nil || !reflect.DeepEqual(got, b) || !reflect.DeepEqual(b.Items, original) {
		t.Fatal("partial bill modified inventory")
	}
	costs[1].Count = 750
	got, _, err = PayDungeonEntry(b, NewAccountMaterials(), costs, nil, 1900000000)
	if err != nil || len(got.Items) != 0 || !reflect.DeepEqual(b.Items, original) {
		t.Fatalf("split stacks: %v %v", got, err)
	}
	b.Items[0].ExpireTime = 1800000000
	if _, _, err = PayDungeonEntry(b, NewAccountMaterials(), costs, nil, 1900000000); err == nil {
		t.Fatal("expired ticket accepted")
	}
}

func TestDungeonEntryPaymentOverlappingAndShared(t *testing.T) {
	b := Bag{Items: []BagItem{{Slot: 100, Template: 3037, Amount: 2}}}
	m, _, err := NewAccountMaterials().Add(3037, 5)
	if err != nil {
		t.Fatal(err)
	}
	got, next, err := PayDungeonEntry(b, m, []catalog.DungeonEntryCost{{Template: 3037, Count: 7, Consume: true}}, nil, 1900000000)
	if err != nil || len(got.Items) != 0 || next.Count(3037) != 0 || m.Count(3037) != 5 {
		t.Fatalf("shared payment %v %v", next, err)
	}
	_, _, err = PayDungeonEntry(b, m, []catalog.DungeonEntryCost{{Template: 3037, Count: 4, Consume: true}, {Template: 3037, Count: 4, Consume: true}}, nil, 1900000000)
	if err == nil || m.Count(3037) != 5 || b.Items[0].Amount != 2 {
		t.Fatal("overlapping costs were not atomic")
	}
}

func TestDungeonEntryPaymentSourceAlternatives(t *testing.T) {
	costs := []catalog.DungeonEntryCost{{Template: 81, Count: 49, Consume: true}}
	alternatives := map[uint32][]uint32{81: {82}}
	bag := Bag{Items: []BagItem{{Slot: 100, Template: 81, Amount: 9}, {Slot: 101, Template: 82, Amount: 40}}}
	paid, _, err := PayDungeonEntry(bag, NewAccountMaterials(), costs, alternatives, 1900000000)
	if err != nil || len(paid.Items) != 0 || bag.Items[1].Amount != 40 {
		t.Fatalf("alternative ticket payment: %v %v", paid.Items, err)
	}
	bag.Items[0].Amount = 8
	paid, _, err = PayDungeonEntry(bag, NewAccountMaterials(), costs, alternatives, 1900000000)
	if err == nil || !reflect.DeepEqual(paid.Items, bag.Items) {
		t.Fatal("insufficient mixed tickets modified inventory")
	}
	bag.Items[0].Amount = 9
	bag.Items[1].ExpireTime = 1800000000
	if _, _, err = PayDungeonEntry(bag, NewAccountMaterials(), costs, alternatives, 1900000000); err == nil {
		t.Fatal("expired alternative ticket accepted")
	}
}
