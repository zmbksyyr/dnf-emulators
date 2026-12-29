package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
)

// itemByTemplate 由 main() 在装载目录之后装上实现。装在包级是因为"这一条行要不要带
// 尾部 u32"的判定同时被 main.go 的连接处理器与 entry.go 的入口投递需要,两处必须用
// 同一份结论(入口那条 worn_restored 与城镇里的 worn 刷新是同一条通道)。
var itemByTemplate func(uint32) (catalog.Item, bool)

// avatarPartKinds 是**客户端自己那张类型表**里编号 ≤ 11 的全部名字,也就是
// `0x145F17180` 判 `[定义+0x848] <= 0xb` 时为真的种类。
//
// 取证(2026-09-17,静态,client/DNF.exe 55.9.19.0;注册函数 `0x147478880`)。
// 该函数起手把 12 件时装部件登记成 0..11,再往下才是 `[weapon]`=12、`[title name]`=13 …
// 所以 `<= 0xb` 正好切在"时装部件"这一段。头三件的字面量地址与文本:
//
//	0x14B945BF0 = [hat avatar]        (=0)
//	0x14B945C18 = [hair avatar]       (=1)
//	0x14B945C40 = [face avatar]       (=2)
//
// 结尾两件是 `[weapon avatar]`(=10)与 `[aura skin avatar]`(=11);用户买的
// 武器装扮 412600242 就是 `[weapon avatar]`,必须带尾部那 4 字节。
//
// 用**精确名字**而不是 `strings.Contains(kind, "avatar")`:PVF 里还有 `[avatar gift]`
// (商城商品 100613 的时装礼券,脚本在 `stackable/cash/`)、以及商城分区名 `[avatar cube]`
// /`[avatar dye]` 这些**不在** 0x848 这张类型表里的名字。把它们当成 ≤ 11,会让金库
// (空间 2)那种"不是 212 就是 216"的行平白多写 4 字节。
// 值就是**部位号**,顺序与 0x147478880 登记时写进 0x848 的编号一致:
// 帽子 0、头发 1、脸 2、上衣 3、下装 4、鞋 5、胸 6、腰 7、皮肤 8、光环 9、
// 武器装扮 10、光环皮肤 11。actor_detail 的装备段要用这个号当行首字节
// (见 gamewire.WornAvatar),所以这里直接存编号,不再单存一个 bool 表。
var avatarPartKinds = map[string]byte{
	"[hat avatar]": 0, "[hair avatar]": 1, "[face avatar]": 2,
	"[coat avatar]": 3, "[pants avatar]": 4, "[shoes avatar]": 5,
	"[breast avatar]": 6, "[waist avatar]": 7, "[skin avatar]": 8,
	"[aurora avatar]": 9, "[weapon avatar]": 10, "[aura skin avatar]": 11,
}

// avatarPartIndex 回答"这件时装是哪个部位",即客户端那张类型表里 ≤ 11 的编号。
// 查不到(不是时装 / 目录里没有 / 删格行)返回 ok=false,调用方不要把这种行塞进
// actor_detail 的装备段 —— 部位号拿错会让客户端把物品建到别的槽位上。
func avatarPartIndex(template uint32) (byte, bool) {
	if template == ^uint32(0) || itemByTemplate == nil {
		return 0, false
	}
	item, ok := itemByTemplate(template)
	if !ok {
		return 0, false
	}
	part, ok := avatarPartKinds[item.Kind]
	return part, ok
}

// avatarTypeRow 回答"客户端按这个物品号查表(`0x145F17180`)会不会为真",即
// `0x140261DD0(物品管理器, 物品号, 1)` 取到定义后 `[定义+0x848] <= 0xb`。
// 它同时是"空间 3 的行要不要带两段长度前缀块"与"NOTI14 的行要不要带尾部 u32"的开关
// (见 gamewire.SpaceRow / gamewire.spaceCarriesAvatarBlocks)。
//
// 删格行(`template == ^uint32(0)`)与目录里查不到的模板都返回假:`0x145F17180` 本体是
// `test rax,rax / je → xor al,al`,定义取不到就直接返回假,连 0x848 都不读。
func avatarTypeRow(template uint32) bool {
	_, ok := avatarPartIndex(template)
	return ok
}

// spaceRowsFor 把一批存档物品编成"某一个空间"的 NOTI14 行。
//
// **必须逐行判定,不能整包共用一个长度**:空间 3(已装备)里如果有**时装**(类型 ≤ 11),
// 那条行是 212 + 两段空块 + 尾部 u32 = 224 字节,普通装备仍然是 212
// (机器码级复验见 docs/evidence/2026-09-17/noti14-row-shape/README.md:
// `noti14-row-space3-full-227.bin` → `CURSOR 14 227 reads 6`,
// `noti14-row-space3-gear-215.bin` → `CURSOR 14 215 reads 3`)。
//
// 这正是 v88 之前三处 `gamewire.ItemList(3, worn, false)` 的问题:它一律写 212,
// 一旦身上带着时装,客户端会按 224 读,把**后面那条记录的字节当成块长度**,于是
// 块载荷读越界 → `0xC0000005`(0x147244330 的越界分支故意写空指针)。
func spaceRowsFor(items []characters.Item, space byte) []gamewire.SpaceRow {
	rows := make([]gamewire.SpaceRow, 0, len(items))
	for _, item := range items {
		if item.Space != space {
			continue
		}
		rows = append(rows, gamewire.SpaceRow{
			Record:                gamewire.StoredItemRecord(item),
			TableTypeAtMostEleven: avatarTypeRow(item.Template),
		})
	}
	return rows
}

// normalizeMoveEndpoints 把 CMD19 的一对端点归一到"带物品的那一头当源"（空间/格号/物品号一起换）。
//
// 为什么需要:客户端在**两个方向**都会把空的那一头放在前面,这一点 2026-09-17 两次实测都出现:
//
//	穿脱装备(空间 0↔3):`from_id=0`(空背包格)在前面、`to_id` 是身上那件;
//	装扮栏内部换位(空间 1→1):`from_slot=2 from_id=0` 在前面、`to_slot=4 to_id=412580072`
//	(19:52:44 那条,被我们以 `unsupported item move spaces 1->1` 拒掉了)。
//
// 两头都为空返回 ok=false —— 那不是一次移动,调用方按"不支持"如实拒绝,不猜。
func normalizeMoveEndpoints(move characters.BagMove) (characters.BagMove, bool) {
	switch {
	case move.FromID == 0 && move.ToID != 0:
		// 空的那头在前:把它当目标,物品那头当源。
		move.FromSpace, move.ToSpace = move.ToSpace, move.FromSpace
		move.FromSlot, move.ToSlot = move.ToSlot, move.FromSlot
		move.FromID, move.ToID = move.ToID, 0
		return move, true
	case move.FromID == 0:
		return move, false
	default:
		return move, true
	}
}
