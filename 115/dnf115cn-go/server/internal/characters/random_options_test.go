package characters

import (
	"context"
	"path/filepath"
	"testing"
)

func TestRandomOptionUnsealCommitsItemAndGoldOnce(t *testing.T) {
	ctx := context.Background()
	store, err := Open(filepath.Join(t.TempDir(), "random.sqlite"))
	if err != nil {
		t.Fatal(err)
	}
	defer store.Close()
	if err = store.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	if err = store.OpenQuests(ctx); err != nil {
		t.Fatal(err)
	}
	role, err := store.Create(ctx, "RandomSeal", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	if _, err = store.CollectGold(ctx, role.ID, "seed", 200); err != nil {
		t.Fatal(err)
	}
	item, err := store.Collect(ctx, role.ID, "quest-sword", 101040191, 48)
	if err != nil {
		t.Fatal(err)
	}
	options := []RandomOptionData{{Type: 15, Value1: 9, Value2: 57}, {Type: 41, Value1: 1, Value2: 2}}
	updated, balance, changed, err := store.UnsealRandomOptions(ctx, role.ID, item.Slot, 100, "pvf:test", options)
	if err != nil || !changed || balance != 100 || updated.RandomOptionCount != 2 || updated.RandomOptionTypes[0] != 15 || updated.RandomOptionValue2[1] != 2 {
		t.Fatal(updated, balance, changed, err)
	}
	_, balance, changed, err = store.UnsealRandomOptions(ctx, role.ID, item.Slot, 100, "pvf:test", []RandomOptionData{{Type: 16, Value1: 1, Value2: 1}})
	if err != nil || changed || balance != 100 {
		t.Fatal(balance, changed, err)
	}
	items, err := store.Items(ctx, role.ID)
	if err != nil || len(items) != 1 || items[0].RandomOptionCount != 2 || items[0].RandomOptionTypes != [3]byte{15, 41, 0} {
		t.Fatal(items, err)
	}
}
