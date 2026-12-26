package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"testing"
)

// stubClassifiers 装上"目录查表"的替身,让 avatarTypeRow 的判定可以在没有 PVF 的情况下
// 被测到。名字与物品号都对应本机 PVF:412600242 的 [equipment type] 是 [weapon avatar]
// (客户端类型表里 =10,≤ 11),1000 是普通 [weapon](=12),2681594 是 [avatar gift]
// (商城 100613 的时装礼券,**不在** 0x848 那张类型表里)。
func stubClassifiers(t *testing.T) {
	t.Helper()
	kinds := map[uint32]string{412600242: "[weapon avatar]", 1000: "[weapon]", 2681594: "[avatar gift]"}
	previous := itemByTemplate
	itemByTemplate = func(template uint32) (catalog.Item, bool) {
		kind, ok := kinds[template]
		if !ok {
			return catalog.Item{}, false
		}
		return catalog.Item{ID: template, Kind: kind}, true
	}
	t.Cleanup(func() { itemByTemplate = previous })
}

// 只有客户端类型表里编号 ≤ 11 的那 12 个时装部件名字算真。`[avatar gift]` 只是名字里
// 带 avatar,不在类型表里,必须算假 —— 它进金库时那条行只能是 212 字节。
func TestAvatarTypeRowUsesTheExactTwelvePartKinds(t *testing.T) {
	stubClassifiers(t)
	if !avatarTypeRow(412600242) {
		t.Fatalf("[weapon avatar] must be a type-11 row")
	}
	if avatarTypeRow(1000) {
		t.Fatalf("[weapon] is type 12 and must not be a type-11 row")
	}
	if avatarTypeRow(2681594) {
		t.Fatalf("[avatar gift] is not in the client type table and must not be a type-11 row")
	}
	// 删格行与未知模板:0x145F17180 取不到定义就直接返回假。
	if avatarTypeRow(^uint32(0)) || avatarTypeRow(987654321) {
		t.Fatalf("delete rows and unknown templates must classify as false")
	}
}

// 空间 3(已装备)的行必须逐行定长:普通装备 212、已装备的时装 224,任何一条算错都会让
// 后面那条记录整体错位。
func TestSpaceRowsForSizesSpaceThreeEquipmentAndAvatarRows(t *testing.T) {
	stubClassifiers(t)
	items := []characters.Item{
		{Space: 3, Slot: 12, Template: 1000},
		{Space: 3, Slot: 0, Template: 412600242},
		{Space: 3, Slot: 1, Template: 2681594},
		{Space: 3, Slot: 2, Template: ^uint32(0)},
		{Space: 0, Slot: 5, Template: 412600242}, // 主背包的行不属于空间 3
	}
	rows := spaceRowsFor(items, 3)
	if len(rows) != 4 {
		t.Fatalf("rows = %d, want 4 (space 0 must be skipped)", len(rows))
	}
	body := gamewire.SpaceItemUpdate(3, rows)
	const want = 3 + 212 + 224 + 212 + 212
	if len(body) != want {
		t.Fatalf("space-3 body = %d bytes, want %d (212 + 224 + 212 + 212 with header)", len(body), want)
	}
	if body[0] != 3 || binary.LittleEndian.Uint16(body[1:]) != 4 {
		t.Fatalf("header = % x, want space 3 count 4", body[:3])
	}
	if got := binary.LittleEndian.Uint16(body[3:]); got != 12 {
		t.Fatalf("first row slot = %d, want 12", got)
	}
	// 第二条(时装)必须正好落在 212 的整数倍处,否则整条流从它开始就错位。
	if got := binary.LittleEndian.Uint16(body[3+212:]); got != 0 {
		t.Fatalf("avatar row slot = %d, want 0", got)
	}
	if got := binary.LittleEndian.Uint32(body[3+212+2:]); got != 412600242 {
		t.Fatalf("avatar row template = %d, want 412600242", got)
	}
	// 第三条(时装礼券)紧跟 224 之后 —— 这是"少写 12 字节就会错位"的那个位置。
	if got := binary.LittleEndian.Uint16(body[3+212+224:]); got != 1 {
		t.Fatalf("gift row slot = %d, want 1", got)
	}
	if got := binary.LittleEndian.Uint32(body[3+212+224+2:]); got != 2681594 {
		t.Fatalf("gift row template = %d, want 2681594", got)
	}
}

// 空间 2(金库)不读两段长度前缀块,但尾部 u32 仍按物品表类型:时装 216、普通装备 212。
func TestSpaceRowsForSizesVaultRowsByItemType(t *testing.T) {
	stubClassifiers(t)
	items := []characters.Item{
		{Space: 2, Slot: 0, Template: 412600242},
		{Space: 2, Slot: 1, Template: 1000},
	}
	body := gamewire.SpaceItemUpdate(2, spaceRowsFor(items, 2))
	if len(body) != 3+216+212 {
		t.Fatalf("vault body = %d bytes, want %d", len(body), 3+216+212)
	}
}

// 城镇里"穿时装"那道门(CMD19 的 空间1↔3 分支)用的就是 avatarTypeRow。用**当前 PVF 投影
// 出来的真实三层目录**装上 itemByTemplate,证明:商城买的那件武器装扮能过门,而商城礼券
// `[avatar gift]` 仍然被挡在外面(它是可堆叠礼券,不是穿戴物)。
//
// 这条测试对应的是用户 2026-09-17 的实测失败:
// `item_move_rejected: space 1/3 move source is not an avatar (kind "")`。
func TestAvatarWearGateAcceptsPurchasedCeraAvatarThroughRealCatalogs(t *testing.T) {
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
	previous := itemByTemplate
	itemByTemplate = resolver.Item
	t.Cleanup(func() { itemByTemplate = previous })

	weaponAvatar, ok := ceraShop.Product(628003)
	if !ok {
		t.Fatal("commodity 628003 must exist in the current cera shop catalog")
	}
	// 这就是用户拖到身上的那一件(请求 hex 里的 fromID = 0x1897C7B1 = 412600241)。
	if !avatarTypeRow(weaponAvatar.ItemID) {
		t.Fatalf("purchased avatar %d (%s) must pass the wear gate", weaponAvatar.ItemID, weaponAvatar.Kind)
	}
	// 礼券:名字里带 avatar,但客户端类型表里没有它 ⇒ 仍然要挡。
	gift, ok := ceraShop.Product(100613)
	if !ok {
		t.Fatal("commodity 100613 ([avatar gift]) must exist in the current cera shop catalog")
	}
	if gift.Kind != "[avatar gift]" {
		t.Fatalf("commodity 100613 kind = %q", gift.Kind)
	}
	if avatarTypeRow(gift.ItemID) {
		t.Fatalf("stackable gift certificate %d must not pass the wear gate", gift.ItemID)
	}
	// 未知模板与 0:照旧拒绝。
	if avatarTypeRow(0) || avatarTypeRow(987654321) {
		t.Fatal("template 0 and unknown templates must not pass the wear gate")
	}
}

// normalizeMoveEndpoints 是 CMD19 端点归一:客户端在三个方向都会把"空的那一头"放在前面。
// 这条测试把 2026-09-17 实测到的三条报文固定下来(装扮栏内部换位那条是 19:52:44 的原文,
// 脱下那条是 23:58:02/03 的原文 —— 它们当时都被服务端拒了,用户看到"能穿不能脱")。
func TestNormalizeMoveEndpointsPutsTheCarryingEndpointFirst(t *testing.T) {
	// 装扮栏内部换位(空间 1→1)的实际报文:
	//   from_slot=2 from_id=0  →  to_slot=4 to_id=412580072
	// 归一后应当是"第 4 格那件挪到第 2 格"。
	shuffled, ok := normalizeMoveEndpoints(characters.BagMove{FromSpace: 1, FromSlot: 2, FromID: 0, ToSpace: 1, ToSlot: 4, ToID: 412580072})
	if !ok || shuffled.FromSlot != 4 || shuffled.ToSlot != 2 || shuffled.FromID != 412580072 || shuffled.ToID != 0 {
		t.Fatalf("space 1->1 normalize = %+v ok=%v", shuffled, ok)
	}

	// 穿脱装备(空间 0↔3)的实测约定:空背包格在前、身上那件在后。
	removed, ok := normalizeMoveEndpoints(characters.BagMove{FromSpace: 0, FromSlot: 14, FromID: 0, ToSpace: 3, ToSlot: 21, ToID: 400070177})
	if !ok || removed.FromSpace != 3 || removed.FromSlot != 21 || removed.FromID != 400070177 || removed.ToSpace != 0 || removed.ToSlot != 14 {
		t.Fatalf("space 0->3 normalize = %+v ok=%v", removed, ok)
	}

	// 脱下时装(空间 1↔3)的实际报文:空装扮格在前、身上那件在后。
	avatarOff, ok := normalizeMoveEndpoints(characters.BagMove{FromSpace: 1, FromSlot: 0, FromID: 0, ToSpace: 3, ToSlot: 8, ToID: 412580072})
	if !ok || avatarOff.FromSpace != 3 || avatarOff.FromSlot != 8 || avatarOff.FromID != 412580072 || avatarOff.ToSpace != 1 || avatarOff.ToSlot != 0 {
		t.Fatalf("space 1->3 (unequip) normalize = %+v ok=%v", avatarOff, ok)
	}

	// 两个格子都有东西 = 交换,原样返回。
	swapped, ok := normalizeMoveEndpoints(characters.BagMove{FromSpace: 3, FromSlot: 10, FromID: 412600241, ToSpace: 1, ToSlot: 6, ToID: 412600242})
	if !ok || swapped.FromSlot != 10 || swapped.ToSlot != 6 || swapped.FromID != 412600241 || swapped.ToID != 412600242 {
		t.Fatalf("swap pair must pass through: %+v ok=%v", swapped, ok)
	}

	// 两头都空不是一次移动。
	if _, ok = normalizeMoveEndpoints(characters.BagMove{FromSpace: 1, FromSlot: 3, FromID: 0, ToSpace: 1, ToSlot: 5, ToID: 0}); ok {
		t.Fatal("two empty endpoints must not normalize into a move")
	}
}
