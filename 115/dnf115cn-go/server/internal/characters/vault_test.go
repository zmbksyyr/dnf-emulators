package characters

import (
	"context"
	"dnflocal/internal/catalog"
	"path/filepath"
	"testing"
)

// vaultFixtureLookup 给金库测试一份最小物品定义:一件装备 + 一种上限 3 的可堆叠物。
// 数值只服务于测试,不代表业务数据。
func vaultFixtureLookup() func(uint32) (catalog.Item, bool) {
	defs := map[uint32]catalog.Item{
		9001: {ID: 9001, Kind: "[weapon]"},
		9002: {ID: 9002, Kind: "[waste]", Stackable: true, StackLimit: 3},
	}
	return func(template uint32) (catalog.Item, bool) {
		v, ok := defs[template]
		return v, ok
	}
}

func openVaultStore(t *testing.T, slots uint16) (*Store, Role) {
	t.Helper()
	s, e := Open(filepath.Join(t.TempDir(), "vault.sqlite"), Policy{InitialFatigue: 156, InitialVaultSlots: slots})
	if e != nil {
		t.Fatal(e)
	}
	t.Cleanup(func() { s.Close() })
	if e = s.OpenGameplay(context.Background()); e != nil {
		t.Fatal(e)
	}
	r, e := s.Create(context.Background(), "VaultTest", 16, make([]byte, 10))
	if e != nil {
		t.Fatal(e)
	}
	return s, r
}

// TestVaultEquipmentRoundTrip 钉住装备的"背包→金库→背包"闭环:实例 id 必须保住
// (item_random_options 按 item_id 关联),金库容量来自存档/策略,越界格必须拒绝。
func TestVaultEquipmentRoundTrip(t *testing.T) {
	ctx := context.Background()
	s, r := openVaultStore(t, 8)
	lookup := vaultFixtureLookup()
	weapon, e := s.Collect(ctx, r.ID, "vault-weapon", 9001, 3)
	if e != nil {
		t.Fatal(e)
	}
	if weapon.Slot < 9 || weapon.Slot > 64 {
		t.Fatalf("fixture weapon did not land in the equipment bag range: %d", weapon.Slot)
	}
	moved, e := s.MoveVaultSlot(ctx, r.ID,
		VaultEndpoint{Space: 0, Slot: weapon.Slot, Template: 9001},
		VaultEndpoint{Space: VaultSpace, Slot: 0},
		0, lookup)
	if e != nil {
		t.Fatal(e)
	}
	if moved.Present[0] || !moved.Present[1] || moved.Rows[1].Slot != 0 || moved.Rows[1].Template != 9001 || moved.Amount != 1 {
		t.Fatalf("vault deposit %+v", moved)
	}
	if moved.Endpoints[1].Space != VaultSpace || moved.Endpoints[1].Slot != 0 {
		t.Fatalf("vault endpoints %+v", moved.Endpoints)
	}
	slots, rows, e := s.Vault(ctx, r.ID)
	if e != nil {
		t.Fatal(e)
	}
	if slots != 8 || len(rows) != 1 || rows[0].Slot != 0 || rows[0].Template != 9001 {
		t.Fatalf("vault contents %d %v", slots, rows)
	}
	items, e := s.Items(ctx, r.ID)
	if e != nil {
		t.Fatal(e)
	}
	found := false
	for _, i := range items {
		if i.Space != VaultSpace {
			continue
		}
		found = true
		if i.ID != weapon.ID || i.Template != 9001 {
			t.Fatalf("vault instance was recreated: %+v (want id %d)", i, weapon.ID)
		}
	}
	if !found {
		t.Fatal("vault equipment vanished from the items table")
	}
	back, e := s.MoveVaultSlot(ctx, r.ID,
		VaultEndpoint{Space: VaultSpace, Slot: 0, Template: 9001},
		VaultEndpoint{Space: 0, Slot: weapon.Slot},
		0, lookup)
	if e != nil {
		t.Fatal(e)
	}
	if back.Present[0] || !back.Present[1] || back.Rows[1].Slot != weapon.Slot || back.Rows[1].ID != weapon.ID {
		t.Fatalf("vault withdrawal %+v", back)
	}
	if _, rows, e = s.Vault(ctx, r.ID); e != nil || len(rows) != 0 {
		t.Fatalf("vault not emptied: %v %v", rows, e)
	}
	// 容量 8 表示合法格号是 0..7:8 号格必须拒绝,而不是静默写进容量之外。
	if _, e = s.MoveVaultSlot(ctx, r.ID,
		VaultEndpoint{Space: 0, Slot: weapon.Slot, Template: 9001},
		VaultEndpoint{Space: VaultSpace, Slot: 8},
		0, lookup); e == nil {
		t.Fatal("vault accepted a slot at its capacity")
	}
	// 只有空间 0 与空间 2 参与,其它容器如实拒绝。
	if _, e = s.MoveVaultSlot(ctx, r.ID,
		VaultEndpoint{Space: 1, Slot: 0, Template: 9001},
		VaultEndpoint{Space: VaultSpace, Slot: 0},
		0, lookup); e == nil {
		t.Fatal("vault move accepted an unsourced container")
	}
}

// TestVaultStackMergeAndSplit 钉住可堆叠物的合并、拆分与上限:vault_stackables 与
// stackable_items 是两张表(主键没有空间列),跨表合并必须按 PVF 上限截断。
func TestVaultStackMergeAndSplit(t *testing.T) {
	ctx := context.Background()
	s, r := openVaultStore(t, 4)
	lookup := vaultFixtureLookup()
	if _, e := s.CollectStackable(ctx, r.ID, "stack-one", 9002, 3); e != nil {
		t.Fatal(e)
	}
	deposit, e := s.MoveVaultSlot(ctx, r.ID,
		VaultEndpoint{Space: 0, Slot: 65, Template: 9002},
		VaultEndpoint{Space: VaultSpace, Slot: 1},
		0, lookup)
	if e != nil {
		t.Fatal(e)
	}
	if deposit.Amount != 1 || !deposit.Present[1] || deposit.Rows[1].Quantity != 1 {
		t.Fatalf("first vault deposit %+v", deposit)
	}
	for _, origin := range []string{"stack-two", "stack-three"} {
		if _, e = s.CollectStackable(ctx, r.ID, origin, 9002, 3); e != nil {
			t.Fatal(e)
		}
	}
	merge, e := s.MoveVaultSlot(ctx, r.ID,
		VaultEndpoint{Space: 0, Slot: 65, Template: 9002},
		VaultEndpoint{Space: VaultSpace, Slot: 1, Template: 9002},
		0, lookup)
	if e != nil {
		t.Fatal(e)
	}
	if merge.Amount != 2 || merge.Rows[1].Quantity != 3 || merge.Present[0] {
		t.Fatalf("vault merge %+v", merge)
	}
	if _, e = s.CollectStackable(ctx, r.ID, "stack-four", 9002, 3); e != nil {
		t.Fatal(e)
	}
	if _, e = s.MoveVaultSlot(ctx, r.ID,
		VaultEndpoint{Space: 0, Slot: 65, Template: 9002},
		VaultEndpoint{Space: VaultSpace, Slot: 1, Template: 9002},
		0, lookup); e == nil {
		t.Fatal("vault merged past the PVF stack limit")
	}
	out, e := s.MoveVaultSlot(ctx, r.ID,
		VaultEndpoint{Space: VaultSpace, Slot: 1, Template: 9002},
		VaultEndpoint{Space: 0, Slot: 66},
		2, lookup)
	if e != nil {
		t.Fatal(e)
	}
	if out.Amount != 2 || out.Rows[0].Quantity != 1 || out.Rows[1].Quantity != 2 {
		t.Fatalf("vault partial withdrawal %+v", out)
	}
	_, rows, e := s.Vault(ctx, r.ID)
	if e != nil || len(rows) != 1 || rows[0].Slot != 1 || rows[0].Quantity != 1 {
		t.Fatalf("vault stack after split %v %v", rows, e)
	}
}
