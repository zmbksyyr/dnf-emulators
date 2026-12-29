package characters

import (
	"context"
	"testing"
)

func TestGoldDiscardDebitsOnce(t *testing.T) {
	ctx := context.Background()
	store, err := Open(a01TestDBPath(t, "discard.sqlite"))
	if err != nil {
		t.Fatal(err)
	}
	defer store.Close()
	if err = store.OpenQuests(ctx); err != nil {
		t.Fatal(err)
	}
	role, err := store.Create(ctx, "DiscardGold", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	if _, err = store.CollectGold(ctx, role.ID, "seed", 50); err != nil {
		t.Fatal(err)
	}
	for repeat := 0; repeat < 2; repeat++ {
		balance, err := store.DiscardGold(ctx, role.ID, "drop:1", 10)
		if err != nil || balance != 40 {
			t.Fatal(balance, err)
		}
	}
	if _, err = store.DiscardGold(ctx, role.ID, "drop:2", 41); err == nil {
		t.Fatal("insufficient wallet accepted")
	}
}
