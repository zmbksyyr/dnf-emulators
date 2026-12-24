// [115US-NEW:fatigue] 二开新增（上游基线无此文件）
package main

import (
	"context"
	"dfolan/internal/catalog"
	"dfolan/internal/character"
	"dfolan/internal/database"
	"dfolan/internal/inventory"
	"strings"
	"testing"
	"time"
)

// 10.20 玩家反馈：药水说明恢复 156 点，实际只回 30。根因是 RecoverPotion 在
// runtime details 开启时丢弃了 ItemScript 的懒加载结果，解析的是只有路径的
// item.Script.Cells，[add fatigue] 永远取不到、恒走默认 30。本测试用 native
// 归档里真实的 156 点药水（honeytime 50030627）锁住"恢复量取自源脚本"的行为。
func TestFatiguePotionAmountFromSourceScript(t *testing.T) {
	ctx, cancel := context.WithTimeout(context.Background(), 60*time.Second)
	defer cancel()
	fixture, err := database.OpenTestFixture(ctx)
	if err != nil {
		t.Fatal(err)
	}
	defer func() {
		if err := fixture.Close(); err != nil {
			t.Error(err)
		}
	}()
	s := fixture.Storage()
	for _, migrate := range []func(context.Context) error{s.Migrate, s.MigrateFatigue} {
		if err = migrate(ctx); err != nil {
			t.Fatal(err)
		}
	}
	account, err := s.DevelopmentAccount(ctx, "fatigue-potion-amount")
	if err != nil {
		t.Fatal(err)
	}
	role, err := s.CreateCharacter(ctx, database.Character{AccountID: account, Name: "PotionAmount", Request: []byte{0}, ConfigVersion: strings.Repeat("a", 64), State: []byte(`{}`)}, 24)
	if err != nil {
		t.Fatal(err)
	}

	shop := nativeShopPilot(t, false)
	c := catalog.LootCatalog{Source: shop.Config.Source, Items: map[uint32]catalog.LootItem{}}
	use, e := shop.StorageCatalog(c)
	if e != nil {
		t.Fatal(e)
	}
	previousSource := catalog.OdysseySource
	catalog.SetOdysseySource(c.Source.Checksum)
	inventory.SetClearCubeSource(c.Source.Checksum)
	t.Cleanup(func() {
		catalog.SetOdysseySource(previousSource)
	})
	archive := catalog.OpenNativeArchive(t)
	index, e := catalog.ImportItemIndex(archive)
	if e != nil {
		t.Fatal(e)
	}
	// 复刻运行时装配链（pvfCoreCatalogs.supplementStackables）：全量堆叠物品
	// 以 Path-only 形态进目录。
	if e = c.SupplementItemIndex(index); e != nil {
		t.Fatal(e)
	}
	use, e = shop.StorageCatalog(c)
	if e != nil {
		t.Fatal(e)
	}
	// 运行时形态：details 懒加载开启后 item.Script 只有路径。
	if e = use.EnableRuntimeDetails(archive, index); e != nil {
		t.Fatal(e)
	}
	potion := uint32(50030627)
	item, ok := index.Items[potion]
	if !ok || item.StackableType != "[expert town potion]" {
		t.Fatalf("source potion drift: %+v", item)
	}
	role.ConfigVersion = use.Source.SaveIdentity()
	role.State = []byte(`{"inventory":{"version":"ordinary-bag-v1","items":[{"slot":66,"Template":50030627,"Amount":2}]}}`)
	if e = fixture.SeedCharacterSnapshot(ctx, role.ID, role.State, role.ConfigVersion); e != nil {
		t.Fatal(e)
	}
	if e = s.MigrateCharacterEvents(ctx); e != nil {
		t.Fatal(e)
	}
	f := &character.FatigueService{Store: s, Rules: character.FatigueRules{DailyLimit: 1056}, Location: time.UTC}
	now := time.Date(2030, 6, 1, 10, 0, 0, 0, time.UTC)
	if _, e = f.State(ctx, role.AccountID, role.ID, now); e != nil {
		t.Fatal(e)
	}
	if e = fixture.SeedFatigueUsage(ctx, role.ID, 200, 300); e != nil {
		t.Fatal(e)
	}
	_, fp, e := f.RecoverPotion(ctx, role, use, 66, now)
	if e != nil {
		t.Fatal(e)
	}
	// 300 上限内的用量 200 被 156 点药水打到 44 —— 说明恢复量来自源脚本而非默认 30。
	if fp.Used != 44 || fp.UsedMax != 300 {
		t.Fatal("potion amount not sourced from PVF", fp)
	}
	// 药水说明「每天可多次使用」：同一时刻的第二次仍被 10 秒冷却拒绝。
	if _, _, e = f.RecoverPotion(ctx, role, use, 66, now); e == nil {
		t.Fatal("cooldown replay admitted")
	}
	// 冷却结束后当天可以再吃一次，恢复量同样来自源脚本。
	_, fp, e = f.RecoverPotion(ctx, role, use, 66, now.Add(time.Minute))
	if e != nil {
		t.Fatal(e)
	}
	// 此时 Used 已经是 44，再恢复 156 会被上限截断为 0。
	if fp.Used != 0 {
		t.Fatal("second potion not sourced from PVF", fp)
	}
	var state []byte
	if state, e = fixture.CharacterState(ctx, role.ID); e != nil {
		t.Fatal(e)
	}
	b, e := inventory.ReadBag(state)
	if e != nil {
		t.Fatal(e)
	}
	for _, v := range b.Items {
		if v.Slot == 66 {
			t.Fatal("depleted stack retained", v)
		}
	}
	t.Log("POTION AMOUNT PASS: 156-point honeytime potion restored 156 (sourced from [add fatigue], not the 30 fallback); same-day reuse admitted after cooldown")
}
