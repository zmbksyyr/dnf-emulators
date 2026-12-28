package inventory

import (
	"dfolan/internal/catalog"
	"math/rand"
	"testing"
)

func loadDecompEconomy(t *testing.T) *catalog.ActivityEconomy {
	t.Helper()
	economy, err := catalog.LoadActivityEconomy("../../configs/activity-economy.json")
	if err != nil {
		t.Fatalf("LoadActivityEconomy failed: %v", err)
	}
	if err := ConfigureDecompCrystals(economy); err != nil {
		t.Fatalf("ConfigureDecompCrystals failed: %v", err)
	}
	t.Cleanup(func() { decompCrystalTable = nil })
	return economy
}

func rewardCount(rewards []DisjointRewardItem, template uint32) uint32 {
	var total uint32
	for _, reward := range rewards {
		if reward.Template == template {
			total += reward.Count
		}
	}
	return total
}

// 六色固定返还：稀有度折叠 3/5→黄、6→绿；表内未列出的不追加。
func TestCalculateDisjointFixedCrystals(t *testing.T) {
	loadDecompEconomy(t)

	cases := []struct {
		rarity   int32
		template uint32
		count    uint32
	}{
		{0, DarkCubeFragmentID, 2},   // 白 → T1 黑 ×2
		{1, LightCubeFragmentID, 8},  // 蓝 → T2 白 ×8
		{2, FireCubeFragmentID, 4},   // 黄 → T3 红 ×4
		{3, FireCubeFragmentID, 4},   // 稀有折叠进黄
		{4, WaterCubeFragmentID, 3},  // 绿 → T4 蓝 ×3
		{5, FireCubeFragmentID, 4},   // 勇者折叠进黄
		{6, WaterCubeFragmentID, 3},  // 传说折叠进绿
		{7, WaterCubeFragmentID, 12}, // 橙 → T4 蓝 ×12
		{8, WaterCubeFragmentID, 35}, // 红 → T4 蓝 ×35
	}
	for _, tc := range cases {
		info := DisjointEquipmentInfo{Template: 999999, Rarity: tc.rarity, MinimumLevel: 110, Value: 1000}
		withFixed := CalculateDisjointRewards(info, rand.New(rand.NewSource(42)))
		info.SourceShop = true
		nativeOnly := CalculateDisjointRewards(info, rand.New(rand.NewSource(42)))
		diff := rewardCount(withFixed, tc.template) - rewardCount(nativeOnly, tc.template)
		if diff != tc.count {
			t.Errorf("rarity %d fixed crystal %d = %d, want %d", tc.rarity, tc.template, diff, tc.count)
		}
	}
}

// 门槛与来源：Lv100 以下、或商城来源，固定返还 ×0，原生产物照常。
func TestCalculateDisjointFixedCrystalsGate(t *testing.T) {
	loadDecompEconomy(t)

	base := DisjointEquipmentInfo{Template: 999999, Rarity: 4, MinimumLevel: 110, Value: 1000}
	withFixed := CalculateDisjointRewards(base, rand.New(rand.NewSource(7)))
	if rewardCount(withFixed, WaterCubeFragmentID) < 3 {
		t.Fatalf("configured table did not add fixed crystals: %+v", withFixed)
	}

	lowLevel := base
	lowLevel.MinimumLevel = 99
	if got := rewardCount(CalculateDisjointRewards(lowLevel, rand.New(rand.NewSource(7))), WaterCubeFragmentID); got != 0 {
		t.Errorf("level < 100 fixed crystals = %d, want 0", got)
	}

	shop := base
	shop.SourceShop = true
	rewards := CalculateDisjointRewards(shop, rand.New(rand.NewSource(7)))
	if got := rewardCount(rewards, WaterCubeFragmentID); got != 0 {
		t.Errorf("source_shop fixed crystals = %d, want 0", got)
	}
	if rewardCount(rewards, ClearCubeFragmentID) == 0 || rewardCount(rewards, EpicSoulID) == 0 {
		t.Errorf("source_shop must keep native products: %+v", rewards)
	}
}

// findDisjointTemplate 找一件 Lv100..114、稀有度为 0/4/7/8（Group0 无彩色晶块附加产物）
// 的普通装备，用于验证入口侧 SourceShop 判定。
func findDisjointTemplate(t *testing.T, eq *EquipmentCatalog) (uint32, int32) {
	t.Helper()
	for _, row := range eq.Rows {
		info := ExtractDisjointEquipmentInfo(row)
		if info.Impossible || info.MinimumLevel < 100 || info.MinimumLevel >= 115 {
			continue
		}
		switch info.Rarity {
		case 0, 4, 7, 8:
		default:
			continue
		}
		switch equipmentTypeKind(row) {
		case "[oath]", "[primer]":
			continue
		}
		return info.Template, info.Rarity
	}
	t.Fatal("no Lv100..114 equipment found for the source_shop test")
	return 0, 0
}

// 入口侧：普通背包分解与装备库分解都走 Bag.Disjoint；SourceShop 命中只砍固定返还。
func TestBagDisjointSourceShopSkipsFixedCrystals(t *testing.T) {
	economy := loadDecompEconomy(t)
	c, rules := testBagCatalog(t)
	eq := testEquipmentCatalog(t, c.Source.Checksum)
	template, rarity := findDisjointTemplate(t, eq)

	disjoint := func(sourceShop bool) DisjointResult {
		bag := Bag{Equipment: []BagEquipment{{Slot: 11, Template: template, Durability: 35, SourceShop: sourceShop}}}
		_, result, err := bag.Disjoint(c, rules, eq, []uint16{11}, 0)
		if err != nil {
			t.Fatalf("disjoint (source_shop=%v): %v", sourceShop, err)
		}
		return result
	}

	tier := decompRarityTier[int(rarity)]
	fixedTemplate, ok := economy.CrystalTier(tier)
	if !ok {
		t.Fatalf("crystal.tiers.%s missing", tier)
	}

	normal := disjoint(false)
	bought := disjoint(true)
	var normalFixed, boughtFixed uint32
	for _, reward := range normal.Rewards {
		if reward.Template == fixedTemplate {
			normalFixed += reward.Count
		}
	}
	for _, reward := range bought.Rewards {
		if reward.Template == fixedTemplate {
			boughtFixed += reward.Count
		}
	}
	if normalFixed == 0 {
		t.Fatalf("normal disjoint at rarity %d did not add fixed crystal %d: %+v", rarity, fixedTemplate, normal.Rewards)
	}
	if boughtFixed != 0 {
		t.Errorf("source_shop disjoint kept fixed crystals: %d x %d", boughtFixed, fixedTemplate)
	}
	// 原生产物（无色小晶块）必须照常。
	var boughtClear uint32
	for _, reward := range bought.Rewards {
		if reward.Template == ClearCubeFragmentID {
			boughtClear += reward.Count
		}
	}
	if boughtClear == 0 {
		t.Errorf("source_shop disjoint dropped native output: %+v", bought.Rewards)
	}
}
