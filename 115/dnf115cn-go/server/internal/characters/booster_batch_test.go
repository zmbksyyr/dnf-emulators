package characters

import (
	"context"
	"testing"
)

func TestBatchBoxesConsumeExactCountAndRollbackEntireBatch(t *testing.T) {
	s, role := boosterStore(t)
	ctx := context.Background()
	_, e := s.db.Exec("INSERT INTO stackable_items VALUES(?,72,490711329,10),(?,121,490708135,10)", role, role)
	if e != nil {
		t.Fatal(e)
	}
	u := BoosterUse{Role: role, Slot: 72, Template: 490711329, Count: 10, Material: 490708135, MaterialCount: 10, Origin: "batch-fixture"}
	for i := 0; i < 10; i++ {
		u.Rewards = append(u.Rewards, BoosterReward{Template: 490711263, Count: 2, Stackable: true, StackLimit: 1000, SlotMin: 65, SlotMax: 120})
	}
	// A late unsupported reward must roll back earlier placements and all costs.
	bad := u
	bad.Rewards = append(append([]BoosterReward(nil), u.Rewards...), BoosterReward{})
	if _, _, e = s.UseBooster(ctx, bad); e == nil {
		t.Fatal("partial batch accepted")
	}
	var n int
	s.db.QueryRow("SELECT quantity FROM stackable_items WHERE character_id=? AND slot=72", role).Scan(&n)
	if n != 10 {
		t.Fatal("failed batch consumed boxes", n)
	}
	box, rewards, e := s.UseBooster(ctx, u)
	if e != nil || box.Quantity != 0 || len(rewards) != 10 {
		t.Fatal(box, rewards, e)
	}
	s.db.QueryRow("SELECT quantity FROM stackable_items WHERE character_id=? AND template=490711263", role).Scan(&n)
	if n != 20 {
		t.Fatal("wrong total reward", n)
	}
	if _, _, e = s.UseBooster(ctx, u); e == nil {
		t.Fatal("replay without boxes granted")
	}
}
