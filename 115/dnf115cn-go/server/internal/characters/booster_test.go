package characters

import (
	"context"
	"path/filepath"
	"testing"
)

func boosterStore(t *testing.T) (*Store, int64) {
	t.Helper()
	ctx := context.Background()
	s, e := Open(filepath.Join(t.TempDir(), "booster.db"))
	if e != nil {
		t.Fatal(e)
	}
	t.Cleanup(func() { s.Close() })
	if e = s.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	role, e := s.Create(ctx, "BoosterTest", 16, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	return s, role.ID
}

// 开箱:扣掉一个箱子、按 [need material] 扣材料、把开出的物品放进它该在的那一页。
func TestUseBoosterConsumesBoxAndMaterialAndPlacesReward(t *testing.T) {
	ctx := context.Background()
	s, role := boosterStore(t)
	if _, e := s.db.Exec("INSERT INTO stackable_items VALUES(?,65,10315001,3),(?,121,10307438,10)", role, role); e != nil {
		t.Fatal(e)
	}
	used, granted, e := s.UseBooster(ctx, BoosterUse{
		Role: role, Origin: "booster:test", Slot: 65, Template: 10315001,
		Material: 10307438, MaterialCount: 5,
		Rewards: []BoosterReward{{Template: 2680314, Count: 2, Stackable: true, SlotMin: 121, SlotMax: 176}},
	})
	if e != nil {
		t.Fatal(e)
	}
	if used.Quantity != 2 {
		t.Fatalf("booster stack now %d, want 2", used.Quantity)
	}
	if len(granted) != 1 || granted[0].Template != 2680314 || granted[0].Count != 2 {
		t.Fatalf("granted %+v", granted)
	}
	if granted[0].Slot < 121 || granted[0].Slot > 176 {
		t.Fatalf("reward placed at slot %d, outside the material page", granted[0].Slot)
	}
	var material uint32
	if e = s.db.QueryRow("SELECT quantity FROM stackable_items WHERE character_id=? AND template=10307438", role).Scan(&material); e != nil {
		t.Fatal(e)
	}
	if material != 5 {
		t.Fatalf("material left %d, want 5", material)
	}
}

// 材料不足或没写数量时整次拒绝,箱子不动。
func TestUseBoosterRefusesWithoutMaterial(t *testing.T) {
	ctx := context.Background()
	s, role := boosterStore(t)
	if _, e := s.db.Exec("INSERT INTO stackable_items VALUES(?,65,10315001,1)", role); e != nil {
		t.Fatal(e)
	}
	if _, _, e := s.UseBooster(ctx, BoosterUse{
		Role: role, Origin: "booster:test", Slot: 65, Template: 10315001,
		Material: 10307438, MaterialCount: 5,
		Rewards: []BoosterReward{{Template: 2680314, Count: 1, Stackable: true, SlotMin: 121, SlotMax: 176}},
	}); e == nil {
		t.Fatal("a missing material must refuse the whole use")
	}
	var quantity uint32
	if e := s.db.QueryRow("SELECT quantity FROM stackable_items WHERE character_id=? AND template=10315001", role).Scan(&quantity); e != nil {
		t.Fatal(e)
	}
	if quantity != 1 {
		t.Fatalf("refused use changed the box stack to %d", quantity)
	}
}

// 奖励无法落位(未取证的页)时也要整次拒绝。
func TestUseBoosterRefusesRewardWithoutPage(t *testing.T) {
	ctx := context.Background()
	s, role := boosterStore(t)
	if _, e := s.db.Exec("INSERT INTO stackable_items VALUES(?,65,10315001,1)", role); e != nil {
		t.Fatal(e)
	}
	if _, _, e := s.UseBooster(ctx, BoosterUse{
		Role: role, Origin: "booster:test", Slot: 65, Template: 10315001,
		Rewards: []BoosterReward{{Template: 2680314, Count: 1, Stackable: true}},
	}); e == nil {
		t.Fatal("a reward without a sourced bag page must refuse the whole use")
	}
}
