package main

import (
	"context"
	"encoding/hex"
	"path/filepath"
	"testing"

	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
)

// 用户 2026-09-17 实测那次"买了时装穿不上"的 CMD19 请求原文(来自
// runtime/play-v85-20260917-135634/events.jsonl 的 item_move_rejected.request_hex)。
//
// 这条测试只做**解码核对**:证明那条被拒的请求确实是"空间 1 → 空间 3 的时装穿戴",
// 而不是别的动作。把它的字节含义钉在测试里,后面任何"回包形状/字段偏移"的改动
// 一旦动了这条消息的读法,这里会先响。
func TestRecordedAvatarWearRequestDecodesToTheRejectedMove(t *testing.T) {
	const rejected = "010600b1c7971801000000030a000000000000000000ffffffff000000000000"
	raw, e := hex.DecodeString(rejected)
	if e != nil {
		t.Fatal(e)
	}
	move, e := characters.DecodeBagMove(raw)
	if e != nil {
		t.Fatalf("the recorded request must decode: %v", e)
	}
	t.Logf("decoded: from_space=%d from_slot=%d from_id=%d amount=%d to_space=%d to_slot=%d to_id=%d",
		move.FromSpace, move.FromSlot, move.FromID, move.Amount, move.ToSpace, move.ToSlot, move.ToID)
	if move.FromSpace != 1 || move.ToSpace != 3 {
		t.Fatalf("expected a space 1 -> space 3 move, got %d -> %d", move.FromSpace, move.ToSpace)
	}
	// 0x1897C7B1 = 412600241:商城商品 628003 的武器装扮,用户在装扮栏里拖的就是它。
	if move.FromID != 412600241 {
		t.Fatalf("from_id = %d, want the purchased weapon avatar 412600241", move.FromID)
	}
	if move.ToID != 0 {
		t.Fatalf("to_id = %d, want an empty destination", move.ToID)
	}
	if move.ToSlot != 10 {
		t.Fatalf("to_slot = %d, want the client's avatar weapon slot 10", move.ToSlot)
	}
}

// 端到端离线重放:**用当前 PVF 投影出来的真实三层目录**,在临时库里走一遍
// "商城买武器装扮 → 落在装扮栏 → 拖到身上"。
//
// 这就是用户失败的那条路,修复前会在穿戴那道门上断掉:
// `item_move_rejected: space 1/3 move source is not an avatar (kind "")`,
// 因为商城物品既不在 gameplay.json(只收录掉落/任务)也不在 NPC 商店目录里。
// 修复后同一件物品经过 catalog.ItemResolver 的第三层(商城目录)能取到 Kind
// `[weapon avatar]`,过门,并由 SwapEquipmentSlots 落库。
//
// 本测试**只碰临时库**,不打开、不复制活库。
func TestPurchasedCeraAvatarWalksFromShopToBodyInRealCatalogs(t *testing.T) {
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	gameplay, e := catalog.LoadGameplay("../../../data/catalog/gameplay.json", hash)
	if e != nil {
		t.Skipf("gameplay catalog unavailable: %v", e)
	}
	shops, e := catalog.LoadShops("../../../data/catalog/shops.json", hash)
	if e != nil {
		t.Skipf("shop catalog unavailable: %v", e)
	}
	ceraShop, e := catalog.LoadCeraShop("../../../data/catalog/cerashop.json", hash)
	if e != nil {
		t.Skipf("cera shop catalog unavailable: %v", e)
	}
	resolver := catalog.NewItemResolver(gameplay, &shops, ceraShop)

	product, ok := ceraShop.Product(628003)
	if !ok {
		t.Fatal("commodity 628003 must exist in the current cera shop catalog")
	}
	if product.Section != "[avatar]" || product.Kind != "[weapon avatar]" {
		t.Fatalf("commodity 628003 = section %q kind %q, want the [avatar]/[weapon avatar] weapon appearance",
			product.Section, product.Kind)
	}

	// 回归证据:只有两层(游戏目录 → NPC 商店目录)时,这件item 查不到 —— 这就是门
	// 报 `kind ""` 的原因。旧代码正是这么查的。
	if _, found := gameplay.Items[product.ItemID]; found {
		t.Fatalf("template %d unexpectedly present in the gameplay catalog; the regression proof is stale", product.ItemID)
	}
	if _, found := shops.ItemByTemplate(product.ItemID); found {
		t.Fatalf("template %d unexpectedly present in the NPC shop catalog; the regression proof is stale", product.ItemID)
	}
	if _, found := catalog.NewItemResolver(gameplay, &shops, catalog.CeraShop{}).Item(product.ItemID); found {
		t.Fatalf("two-layer lookup must NOT resolve cera-only template %d", product.ItemID)
	}

	ctx := context.Background()
	store, e := characters.Open(filepath.Join(t.TempDir(), "avatar-wear.sqlite"), characters.Policy{InitialFatigue: 156})
	if e != nil {
		t.Fatal(e)
	}
	defer store.Close()
	role, e := store.Create(ctx, "avatar-wear-e2e", 0, make([]byte, 10))
	if e != nil {
		t.Fatal(e)
	}
	if e = store.OpenGameplay(ctx); e != nil {
		t.Fatal(e)
	}
	// wallets 表由 OpenQuests 建;点券列只由初始化路径建(请求路径不跑 DDL,
	// 见 characters.openCeraWallet 的注释,那里记着"请求里 ALTER TABLE 会把会话卡死")。
	if e = store.OpenQuests(ctx); e != nil {
		t.Fatal(e)
	}
	if e = store.EnsureCeraWallet(ctx); e != nil {
		t.Fatal(e)
	}
	if _, e = store.Cera(ctx, role.ID, 50000); e != nil {
		t.Fatal(e)
	}

	// 落位规则与 main.go 的 CMD64 分支同一份:商品分区 [avatar] ⇒ 落装扮背包(空间 1)。
	placement := characters.ItemPlacement{
		Template:   product.ItemID,
		Stackable:  product.Stackable,
		StackLimit: product.StackLimit,
		Avatar:     product.Section == "[avatar]",
	}
	after, bought, e := store.PurchaseWithCera(ctx, role.ID, product.CeraPrice, "cerashop:e2e:628003", placement, product.Count)
	if e != nil {
		t.Fatalf("purchase: %v", e)
	}
	if bought.Space != 1 || bought.Template != product.ItemID {
		t.Fatalf("granted %+v, want template %d in the avatar inventory (space 1)", bought, product.ItemID)
	}
	if after != 50000-product.CeraPrice {
		t.Fatalf("cera after purchase = %d, want %d", after, 50000-product.CeraPrice)
	}

	// 城镇里那道门(CMD19 的空间 1↔3 分支)用 avatarTypeRow 判定。
	previous := itemByTemplate
	itemByTemplate = resolver.Item
	t.Cleanup(func() { itemByTemplate = previous })
	if !avatarTypeRow(bought.Template) {
		item, _ := resolver.Item(bought.Template)
		t.Fatalf("purchased avatar %d (kind %q) must pass the wear gate", bought.Template, item.Kind)
	}

	// 客户端拖到身上时给的目标格:空间 3 的第 10 格(装扮栏里武器装扮的位置)。
	wore, e := store.SwapEquipmentSlots(ctx, role.ID, 1, bought.Slot, 3, 10, bought.Template, 0)
	if e != nil {
		t.Fatalf("wear: %v", e)
	}
	if wore.SourceMoved.Space != 3 || wore.SourceMoved.Slot != 10 || wore.SourceMoved.Template != bought.Template {
		t.Fatalf("worn source moved to %+v, want the avatar on space 3 slot 10", wore.SourceMoved)
	}
	if wore.DestinationHad {
		t.Fatalf("destination slot was expected to be empty, got %+v", wore.DestinationMoved)
	}

	items, e := store.Items(ctx, role.ID)
	if e != nil {
		t.Fatal(e)
	}
	var inBag, onBody bool
	for _, item := range items {
		if item.Template != bought.Template {
			continue
		}
		switch {
		case item.Space == 1:
			inBag = true
		case item.Space == 3 && item.Slot == 10:
			onBody = true
		}
	}
	if inBag || !onBody {
		t.Fatalf("after wearing: avatar still in the inventory=%v, present on the body=%v (items=%+v)", inBag, onBody, items)
	}
}
