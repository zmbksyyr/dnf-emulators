package catalog

import "testing"

// 索引必须与 map 迭代顺序无关:同一物品挂多个商品号时,取**最小商品号**当代表。
func TestCeraShopItemIndexIsDeterministicAndPicksLowestCommodity(t *testing.T) {
	shop := CeraShop{Products: map[uint32]CeraShopProduct{
		900:  {CommodityID: 900, ItemID: 42, Kind: "[weapon avatar]"},
		100:  {CommodityID: 100, ItemID: 42, Kind: "[weapon avatar]"},
		555:  {CommodityID: 555, ItemID: 7, Kind: "[etc]"},
		1000: {CommodityID: 1000, ItemID: 42, Kind: "[weapon avatar]"},
	}}
	index := shop.ItemIndex()
	if len(index) != 2 {
		t.Fatalf("index size = %d, want 2 (42 and 7)", len(index))
	}
	if got := index[42].CommodityID; got != 100 {
		t.Fatalf("template 42 resolves to commodity %d, want the lowest 100", got)
	}
	if got := index[7].Kind; got != "[etc]" {
		t.Fatalf("template 7 kind = %q", got)
	}
}

// 用户 2026-09-17 实测的那一步:商城买的武器装扮 412600241(商品 628003)在城镇里拖到身上时,
// 被自己的服务端以 `item_move_rejected: space 1/3 move source is not an avatar (kind "")` 拒掉
// —— 因为解析器只查"游戏目录 → NPC 商店目录"两层,商城的时装不在那两层里。
//
// 本测试用**当前 PVF 投影出来的真实目录**钉住修复:同一个 ItemResolver 必须能给出它的种类,
// 而且种类必须来自它自己的 PVF 脚本(`[equipment type] [weapon avatar]`)。
func TestCurrentCeraShopAvatarResolvesThroughSharedItemLookup(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	gameplay, e := LoadGameplay("../../../data/catalog/gameplay.json", hash)
	if e != nil {
		t.Skipf("gameplay catalog unavailable: %v", e)
	}
	shops, e := LoadShops("../../../data/catalog/shops.json", hash)
	if e != nil {
		t.Skipf("shop catalog unavailable: %v", e)
	}
	cera, e := LoadCeraShop("../../../data/catalog/cerashop.json", hash)
	if e != nil {
		t.Skipf("cera shop catalog unavailable: %v", e)
	}

	product, ok := cera.Product(628003)
	if !ok {
		t.Fatal("commodity 628003 must exist in the current cera shop catalog")
	}
	if product.Kind != "[weapon avatar]" {
		t.Fatalf("commodity 628003 kind = %q, want [weapon avatar]", product.Kind)
	}

	// 修复前的两层解析器:同一模板三层里查不到 ⇒ 这就是那次"穿不上"的机器成因。
	withoutCera := NewItemResolver(gameplay, &shops, CeraShop{})
	if _, found := withoutCera.Item(product.ItemID); found {
		t.Skipf("template %d is present without the cera shop layer; the regression case no longer applies", product.ItemID)
	}

	resolver := NewItemResolver(gameplay, &shops, cera)
	item, found := resolver.Item(product.ItemID)
	if !found {
		t.Fatalf("template %d must resolve once the cera shop layer is wired in", product.ItemID)
	}
	if item.Kind != "[weapon avatar]" {
		t.Fatalf("resolved kind = %q, want [weapon avatar]", item.Kind)
	}
	if item.Stackable {
		t.Fatalf("an avatar part must not be stackable: %+v", item)
	}
}
