package gamewire

import (
	"dnflocal/internal/characters"
	"encoding/binary"
)

// Current CN fixed item record is 212 bytes (NOTI13 14572db27,
// scene drops14570f58c). Common early fields retain slot+0, item+2,
// data+6 and durability+11; optional extensions are absent for basic free gear.
type ItemRecord [212]byte

func StoredItemRecord(i characters.Item) ItemRecord {
	b := EquipmentRecord(i.Slot, i.Template, i.Durability)
	if i.Quantity > 0 {
		binary.LittleEndian.PutUint32(b[6:], i.Quantity)
	}
	if i.RandomOptionCount > 0 {
		b[0x47] = i.RandomOptionCount
		copy(b[0x48:0x4b], i.RandomOptionTypes[:])
		copy(b[0x4b:0x4e], i.RandomOptionValue1[:])
		copy(b[0x4e:0x51], i.RandomOptionValue2[:])
		b[0x51] = 0
		b[0x52] = 0xff
	}
	// Equipment that entered the amplification growth channel keeps the full
	// 212-byte state as the base; live identity and random options are
	// overlaid so moving or re-rolling options cannot leave stale bytes.
	if len(i.State) == 212 {
		var s ItemRecord
		copy(s[:], i.State)
		binary.LittleEndian.PutUint16(s[0:2], i.Slot)
		binary.LittleEndian.PutUint32(s[2:6], i.Template)
		binary.LittleEndian.PutUint16(s[11:13], i.Durability)
		if i.Quantity > 0 {
			binary.LittleEndian.PutUint32(s[6:10], i.Quantity)
		}
		if i.RandomOptionCount > 0 {
			copy(s[0x47:0x53], b[0x47:0x53])
		}
		return s
	}
	return b
}

type SceneItem struct {
	Object uint32
	Owner  uint16
	Record ItemRecord
}

func MonsterDrops(entity uint16, items []SceneItem) []byte {
	b := binary.LittleEndian.AppendUint16(nil, entity)
	b = binary.LittleEndian.AppendUint16(b, uint16(len(items)))
	for _, i := range items {
		b = binary.LittleEndian.AppendUint32(b, i.Object)
		b = append(b, i.Record[:]...)
		b = append(b, 0, 0, 0, 0)
		b = binary.LittleEndian.AppendUint16(b, 65535)
		b = binary.LittleEndian.AppendUint16(b, i.Owner)
	}
	return append(b, 0, 0, 255, 0, 0)
}

func GoldRecord(gold uint32) ItemRecord {
	var b ItemRecord
	binary.LittleEndian.PutUint32(b[6:], gold)
	return b
}

// CurrencyRecord 是货币行的通用形状:金额在 +6。金币那条已经实测通过:格位 0、模板号 0。
//
// 2026-09-16 实测排除过的组合:格位 1..6(无论模板号是不是 0)都会被客户端当成**物品**
// 放进快捷栏 1..6 格,货币目录仍全 0 —— 说明"格位"在这里是背包格号,只有格位 0 是货币行。
// 于是剩下一个没试过的组合:**格位 0 + 用模板号区分是哪种货币**(0 = 金币,已实测)。
// 这个探针与金币走同一条列表、同一种记录形状,客户端已经接受过,不会像换列表类型那样崩。
func CurrencyRecord(slot, template uint16, amount uint32) ItemRecord {
	var b ItemRecord
	binary.LittleEndian.PutUint16(b[0:], slot)
	binary.LittleEndian.PutUint16(b[2:], template)
	binary.LittleEndian.PutUint32(b[6:], amount)
	return b
}

// SceneGoldRecord keeps the scene slot distinct from the currency amount.
// NOTI38 associates the rendered object and its label through this slot; a
// zero/reused slot makes different drops share presentation state.
func SceneGoldRecord(slot uint16, gold uint32) ItemRecord {
	b := GoldRecord(gold)
	binary.LittleEndian.PutUint16(b[:], slot)
	return b
}

// NOTI14's native reader tests item+2 against -1 before removing a slot.
// Template zero is the real currency item, not the absence of an item.
func EmptyItemRecord(slot uint16) ItemRecord {
	return EquipmentRecord(slot, ^uint32(0), 0)
}

func EquipmentRecord(slot uint16, template uint32, durability uint16) ItemRecord {
	var b ItemRecord
	binary.LittleEndian.PutUint16(b[:], slot)
	binary.LittleEndian.PutUint32(b[2:], template)
	binary.LittleEndian.PutUint16(b[11:], durability)
	return b
}

// AvatarInventoryInit 是装扮背包(空间 1)的容器初始化行,走 NOTI13(id 13)。
//
// 当前客户端 id 13 的空间 1 分支 `0x14572D934`:读一个 u16(`0x147245070`)后交给
// `0x145D824E0(容器, 值)`;紧接着 `0x14572D9B0` **还会无条件再读一个 u16**(条数),
// 读完落到行循环 `0x14572DB00`。
//
// **订正(2026-09-17,v90)**:上一版这里写"空间 1 不读物品记录(记录只在 id 14 里读)",
// 是错的 —— 列表类型 1 **能带记录**,`AvatarInventoryList` 走的正是这条共用路径
// (订正依据同 `SpaceItemUpdate` 上方那段:`0x14572D98B → 0x14572D9B0 call 0x147245070 → 0x14572DB00`)。
// 本函数只发**容器初始化行**、条数填 0,那是"当前实现不带行",不是"客户端读不了"。
// 形状与已经在用的空间 2(个人金库)初始化包一致:`u8 空间号 + u16 值 + u16 条数`。
//
// **这个 u16 是"扩展等级"而不是总容量**:参考实现(90CN)把 id13 list0 的同一个 u16 记作
// `bag_expand_level`(新角色初值 0,老角色保留 8/16/24),list1 记作 `AvatarExpansion`(初值 0)。
// 2026-09-17 实测过一次教训:把它填成客户端界面显示的 120(= 基础容量,不是扩展)后,
// 客户端一进游戏就 `exit=0xC0000409`(安全校验快失败),换回 0 才是"没有买过扩展"的正常值。
// 所以这里的入参叫 level 而不是 capacity,默认给 0。
func AvatarInventoryInit(level uint16) []byte {
	b := []byte{1}
	b = binary.LittleEndian.AppendUint16(b, level)
	return binary.LittleEndian.AppendUint16(b, 0)
}

// AvatarNotice 是"一件时装"的通知体,走 NOTI363(id 363)。
//
// 取证(2026-09-17,静态,当前 CN 55.9.19.0 客户端;处理器 `0x1457622F0`):
//
//	`0x145762347 call 0x1472442F0` → **u32 = 物品模板号**(随后 `0x1457623ED` 拿它去
//	                                  `0x140261DD0(物品管理器, 模板, 1)` 查定义)
//	`0x145762354 call 0x147244140` → u8
//	`0x14576236A call 0x147244140` → u8
//	`0x145762374 call 0x147245070` → u16(随后 `0x145762401` 拿它去 `0x14635F960(角色管理器,
//	                                  u16)` 取角色 —— 队伍位 0 = 本地角色)
//	`0x145762390` 起循环 **8 次**:`0x147245070`(u16 徽章类型)+ `0x147244140`(u8 值)
//	`0x1457623B7 call 0x1472442F0` → u32
//	`0x1457623C4 call 0x147244140` → u8
//
// 也就是"一件时装 + 8 个徽章孔位 + 角色位",之后按模板查定义、按角色位取角色、再走界面
// 消息 `0x504` 刷新。**这与 id 13/14 的物品清单不是一回事** —— 2026-09-17 实测在 id 13
// (含列表体)与 id 14 两条通道上补推时装记录,客户端都在 51~54 毫秒后以 `0xC0000409` 拒绝,
// 所以装扮栏的存货很可能就是这条"单件时装通知"送的。
//
// 未定字段(第二个/第三个 u8、末尾 u32/u8)当前给 0:它们在这段可见代码里没被用于查表,
// 只参与后面的界面消息与角色操作。**整条属于待实测**,发错形状会让客户端在收到包后立刻崩。
func AvatarNotice(template uint32, actorSlot uint16) []byte {
	b := binary.LittleEndian.AppendUint32(nil, template)
	b = append(b, 0, 0)
	b = binary.LittleEndian.AppendUint16(b, actorSlot)
	for i := 0; i < 8; i++ {
		b = binary.LittleEndian.AppendUint16(b, 0) // 徽章类型 0 = 未开孔
		b = append(b, 0)                           // 徽章值
	}
	b = binary.LittleEndian.AppendUint32(b, 0)
	return append(b, 0)
}

// AvatarNoticeSize 是上面那件时装通知的固定长度(u32+u8+u8+u16+8×(u16,u8)+u32+u8)。
const AvatarNoticeSize = 4 + 1 + 1 + 2 + 8*3 + 4 + 1

// AvatarInventoryList 是装扮背包(空间 1)的**完整列表体**,走 NOTI13:
// `u8 1 + u16 扩展等级 + u16 条数 + 每条行`(空间 1 的一条行 = 224 字节)。
//
// 取证(2026-09-17,静态,当前 CN 55.9.19.0 客户端;处理器 0x14572D900 一段):
//
//	id 13 的空间 1 分支 `0x14572D934` 读一个 u16 交给 `0x145D824E0(界面对象, 值)`
//	(`0x146A139C0(win, 0x219)` 取的是**装扮栏界面对象**,所以那个 u16 是界面侧的状态);
//	紧接着 `0x14572D9B0` 无条件再读一个 u16 = **行数**;
//	随后 0x14572DAFD 起的行循环里:
//	  `0x14572DB1E mov edx,0xd4 / call 0x147244330`  → 每条 212 字节
//	  `0x14572DB6E movzx eax,[rsp+0x50] / dec al / test al,0xfd / jne skip`
//	  `0x14572DB79 call 0x1472442F0`                 → **(空间-1)&0xfd==0 时再读一个 u32**,
//	                                                   即**空间 1 与空间 3 的行都带这 4 字节**
//	`0x14572DB48 call 0x145E50B70` / `0x14572DB65 call 0x145E50BB0`
//	                                              → 两段长度前缀块(按空间/类型,见下)
//	所以空间 1 的一条行 = 212 + 4 + 4 + 4 = **224 字节**。缺任何一段都会让客户端把后面
//	记录的字节当成"块长度"读走 —— 2026-09-17 用纯 212 / 212+4 都试过,两次都在收到包
//	几十毫秒内被客户端拒掉(`0xC0000409`,或 2 秒后的 `0xC0000005`),见 v88 的订正说明。
//
// 第二个 u16(值)给 0:客户端界面自己显示"栏位 0/120",而参考实现(90CN)把这个字段记作
// list0 的 bag_expand_level / list1 的 AvatarExpansion,初值都是 0。
func AvatarInventoryList(level uint16, rows []SpaceRow) []byte {
	b := []byte{1}
	b = binary.LittleEndian.AppendUint16(b, level)
	b = binary.LittleEndian.AppendUint16(b, uint16(len(rows)))
	for _, row := range rows {
		// 列表体只有空间 1 这一条,而 NOTI13 的尾部 u32 开关是空间(1 或 3)→ 恒为真。
		b = appendSpaceRow(b, 1, row, true)
	}
	return b
}

// spaceCarriesAvatarBlocks 回答"这个空间的一条行,在 212 字节记录之后还要不要跟两段
// 长度前缀块"。判定直接来自客户端自己的两个同构函数 `0x145E50B70` / `0x145E50BB0`
// ——NOTI13 的行循环(`0x14572DB48` / `0x14572DB65`)与 NOTI14 的行循环
// (`0x14573FDC5` / `0x14573FDE5`)**都**连着调这两个,所以两处形状一致:
//
//	0x145E50B70: cmp r8d,1 ; je 读
//	             cmp r8d,3 ; jne 返回0
//	             mov ecx,edx ; call 0x145F17180   ← 物品表类型 ≤ 11 ?
//	             test al,al ; je 返回0
//	             call 0x1471162D0                 ← 读
//	0x145E50BB0: 同样的三个分支,只是顺序不同(1 / 3+类型判定 / 0x32)
//
// r8d 就是**空间号**(调用点把 [rsp+0x60]/[rsp+0x50] 原样送进去),edx 是物品号。所以:
// 空间 1 与空间 0x32(50) 的行**无条件**带这两段块;空间 3 只有物品表类型 ≤ 11 的行才带;
// 其余空间(含主背包 0)不带。
//
// `0x1471162D0` 本体就是"读一个长度前缀块":先 `0x1472442F0` 读 u32 长度,长度为 0 就结束,
// 否则再 `0x147244330` 读那个长度的字节(读进行处理刚建好的容器对象)。
func spaceCarriesAvatarBlocks(space byte, tableTypeAtMostEleven bool) bool {
	switch space {
	case 1, 0x32:
		return true
	case 3:
		return tableTypeAtMostEleven
	}
	return false
}

// appendLengthPrefixedBlock 写一段"长度前缀块"(客户端 `0x1471162D0` 的读法):
// u32 长度 + 该长度的字节。空块 = 4 个 0,这是"还没开徽章孔 / 没有附加数据"的安全值。
func appendLengthPrefixedBlock(b []byte, block []byte) []byte {
	b = binary.LittleEndian.AppendUint32(b, uint32(len(block)))
	return append(b, block...)
}

// appendSpaceRow 写一条"212 字节记录 + 两段长度前缀块 + 尾部 u32"的行。
//
// extraGate 由**每个处理器自己的判定**给,因为两个处理器的尾部 u32 开关不一样:
//
//	NOTI14 `0x14573FDEE mov ecx,[rbp+0x3f2] / 0x14573FDF4 call 0x145F17180 /
//	       0x14573FE02 call 0x1472442F0` → 开关是**物品表类型 ≤ 11**
//	NOTI13 `0x14572DB6E movzx eax,[rsp+0x50] / dec al / test al,0xfd /
//	       0x14572DB79 call 0x1472442F0` → 开关是**空间 ∈ {1,3}**
//
// (`test al,0xfd` 只在 al & 0xfd == 0 时不跳,即 空间-1 ∈ {0,2} ⇒ 空间 ∈ {1,3}。)
func appendSpaceRow(b []byte, space byte, row SpaceRow, extraGate bool) []byte {
	b = append(b, row.Record[:]...)
	if !row.SuppressBlocks && spaceCarriesAvatarBlocks(space, row.TableTypeAtMostEleven) {
		b = appendLengthPrefixedBlock(b, row.BlockA)
		b = appendLengthPrefixedBlock(b, row.BlockB)
	}
	if extraGate {
		b = binary.LittleEndian.AppendUint32(b, row.Extension)
	}
	return b
}

// SpaceRow 是"某个背包空间里的一条增量记录"。
//
// 一条行 = 212 字节记录 + (可选)两段长度前缀块 + (可选)一个尾部 u32。两段块的开关是
// **空间 + 物品表类型**(见 spaceCarriesAvatarBlocks),尾部 u32 的开关每个处理器不同
// (见 appendSpaceRow)。所以**时装行(空间 1)在 NOTI13 与 NOTI14 里都是 224 字节**。
type SpaceRow struct {
	Record ItemRecord
	// TableTypeAtMostEleven 为真 = 该物品的物品表类型 ≤ 11(时装、宠物这类)。
	// 它同时是"空间 3 的行要不要带两段长度前缀块"的开关,也是 NOTI14 里
	// "尾部 u32 要不要读"的开关,见 spaceCarriesAvatarBlocks / appendSpaceRow。
	TableTypeAtMostEleven bool
	// Extension 是行尾那个 u32:客户端把它作为额外参数交给所在容器的物品构造
	// (NOTI14 里 `0x14573FEB6 container->vtbl[0x320](extra)`)。不读包的路径上
	// 客户端把该参数初始化成 0,所以 0 是安全默认值。
	Extension uint32
	// BlockA / BlockB 是记录之后的两段长度前缀块(按客户端读取顺序,空 = 写一个 u32 0)。
	// 语义还没在本机固定:参考实现(90CN,不同 exe 版本)把这两段叫 avatar socket data 与
	// avatar color data,本机只能确定"分别读进两个刚建好的容器对象"(`0x1478B6820` /
	// `0x14713A1A0`),所以只按顺序留位、不猜内容。
	BlockA []byte
	BlockB []byte
	// SuppressBlocks 为真时不写那两段块 —— **只为配置 `cerashop_avatar_row_mode` 做 A/B
	// 对照**,重现 2026-09-17 修正前的形状(每行少 8 字节,已知会让客户端读流错位)。
	SuppressBlocks bool
}

// SpaceItemUpdate 是"某个背包空间里若干条物品记录"的增量更新体,走 NOTI14(id 14)。
// 主背包(空间 0)的权威快照另走 NOTI13;这里主要给**空间 1(装扮背包)**用:
// (空间 1 的列表体走 `AvatarInventoryList`,那也是 NOTI13 的另一个分支,行形状与这里相同。)
//
// 取证(2026-09-17,静态,当前 CN 55.9.19.0 客户端):
//
//	id 14 处理器 `0x14573FC40`:
//	  `0x14573FCBC mov edx,1 / call 0x147244140`  → u8 空间号
//	  `0x14573FCC6            call 0x147245070`  → u16 条数
//	  `0x14573FD4C mov edx,0xd4 / call 0x147244330` → 每条**定长 212 字节**(0xd4)
//	  `0x14573FDC5 call 0x145E50B70`             → **第一段长度前缀块**(按空间/类型)
//	  `0x14573FDE5 call 0x145E50BB0`             → **第二段长度前缀块**(按空间/类型)
//	  `0x14573FDF4 call 0x145F17180(itemID)`     → 物品表类型 ≤ 11 ?
//	  `0x14573FE02 call 0x1472442F0`             → 是则**再读一个 u32**
//
//	行循环的**回边在 `0x145741C3A jmp 0x14573FD40`**,上面四步都在循环体内,所以它们是
//	**逐行**读的,不是整个列表共读一次。
//
//	`0x145F17180` 本体:`0x140261DD0(物品管理器, itemID, 1)` 取定义,判定
//	`[定义+0x848] <= 0xb`。所以多出的那 4 字节是**按物品类型**决定的,不是按空间号。
//
// 类型编号表(当前 exe 的 `0x147478880`:逐条 `[equipment type]` 文本 → 编号,写进一张映射):
// `[hat avatar]`=0、`[hair avatar]`=1、`[face avatar]`=2、`[coat avatar]`=3、`[pants avatar]`=4、
// `[shoes avatar]`=5、`[breast avatar]`=6、`[waist avatar]`=7、`[skin avatar]`=8、
// `[aurora avatar]`=9、**`[weapon avatar]`=10**、`[aura skin avatar]`=11,之后普通装备从
// `[weapon]`=12、`[title name]`=13、`[coat]`=14… 起。也就是 `< = 11` 正是"时装部件"这一段:
// 用户买的武器装扮是 `[weapon avatar]`=10,它的行必须带这 4 字节。
//
// **订正(2026-09-17,v88)**:上一版把空间 1 的行写成 212+4 = 216 字节,依据是"客户端只读
// 一个 u32"。那是**复验工具的漏桩**造成的误判 —— `userinfo_cursor_oracle.py` 的 `nested`
// 集合里只放了 `0x145E50BB0`,把同构的 `0x145E50B70` 当普通调用桩掉了,于是 oracle 少算
// 一次 4 字节读,才得出"216 正好读满"。把 `0x145E50B70` 也放进 `nested` 之后,同一批
// fixture 立刻报 `overrun 1471162e6`,而 212+4+4+4 = 224 的行读满:
// `noti14-row-full-227.bin`(3 + 224)→ `CURSOR 14 227 reads 6`。
// 参考实现(90CN)记着同一件事:"list-1 行后面两个长度前缀块漏一个就会在时装(尤其
// 武器装扮)购买后立刻终止客户端"。复验记录见 docs/evidence/2026-09-17/noti14-row-shape/。
//
// **订正(2026-09-17,v88)**:上一版写"NOTI13 的空间 1 分支不读记录、只读一个 u16",
// 那是把 `0x14572D934` 这一段当成了整条分支 —— 它读完 u16(扩展等级)后**会落到共用路径**:
// `0x14572D98B` → `0x14572D9B0 call 0x147245070`(行数)→ `0x14572DB00` 起的行循环。
// 所以列表类型 1 **是能带记录的**,`AvatarInventoryList` 走的正是这条路。
//
// 另外两条路都已排除,别再试:
//   - NOTI363(`0x1457622F0`)读的是 template+u8+u8+u16+8×(u16,u8)+u32+u8,不是物品记录。
func SpaceItemUpdate(space byte, rows []SpaceRow) []byte {
	b := []byte{space}
	// **表头就是 u8 空间 + u16 条数**(空间 1 不再多写一个 u16)。
	// 2026-09-17 实测记录:照 id 13 空间 1 的"u8 + u16 值 + u16 条数"给空间 1 也补一个表头 u16
	// 之后,客户端**装扮栏里那件时装直接不显示了**(前一版 u8 + u16 条数是显示出来的)——
	// 所以空间的列表体和这里的增量包**表头并不一样**,按能显示的那一版为准。
	b = binary.LittleEndian.AppendUint16(b, uint16(len(rows)))
	for _, row := range rows {
		b = appendSpaceRow(b, space, row, row.TableTypeAtMostEleven)
	}
	return b
}

// ItemList 是"只带裸记录"的列表体/增量体:表头 `u8 空间 + (空间 0 时 u16 值) + u16 条数`,
// 每条只有 212 字节记录(`restore` 且空间 3 时再补一个 u32)。
//
// **边界(2026-09-17,v88)**:这个函数表达不了"两段长度前缀块",所以它只对
// **物品表类型 > 11 的普通装备**成立。空间 3 里出现时装(类型 ≤ 11)时,每条行还差
// `4+4`(两段空块);那种行请用 `SpaceItemUpdate(3, []SpaceRow{{…, TableTypeAtMostEleven: true}})`。
// 当前调用点里空间 3 = 已装备的普通装备(类型从 12 起),所以现在是安全的。
func ItemList(space byte, rows []ItemRecord, restore bool) []byte {
	b := []byte{space}
	if restore && space == 0 {
		b = append(b, 0, 0)
	}
	b = binary.LittleEndian.AppendUint16(b, uint16(len(rows)))
	for _, r := range rows {
		b = append(b, r[:]...)
		if restore && space == 3 {
			b = append(b, 0, 0, 0, 0)
		}
	}
	return b
}

// MainInventorySnapshot rebuilds the current character's complete main-list
// state.  Current CN consumes list type 0 through NOTI13 as an authoritative
// refresh: currency is the synthetic template-zero row, followed by every
// persisted bag/stackable row.  Use this after mutations whose ACK does not
// carry enough state for the client to reconcile quantities by itself.
func MainInventorySnapshot(items []characters.Item, gold uint32) []byte {
	rows := make([]ItemRecord, 0, len(items)+1)
	rows = append(rows, GoldRecord(gold))
	for _, item := range items {
		if item.Space == 0 {
			rows = append(rows, StoredItemRecord(item))
		}
	}
	return ItemList(0, rows, true)
}

// MainInventorySnapshotWithCurrency 在权威快照里追加额外的货币行(点券/积分这类)。
// 行形状与金币那条一致,只换格位,见 CurrencyRecord 的注释。
func MainInventorySnapshotWithCurrency(items []characters.Item, gold uint32, extra []ItemRecord) []byte {
	if len(extra) == 0 {
		return MainInventorySnapshot(items, gold)
	}
	rows := make([]ItemRecord, 0, len(items)+1+len(extra))
	rows = append(rows, GoldRecord(gold))
	rows = append(rows, extra...)
	for _, item := range items {
		if item.Space == 0 {
			rows = append(rows, StoredItemRecord(item))
		}
	}
	return ItemList(0, rows, true)
}
func MonsterItemDrop(entity uint16, object uint32, owner uint16, row ItemRecord) []byte {
	b := binary.LittleEndian.AppendUint16(nil, entity)
	b = binary.LittleEndian.AppendUint16(b, 1)
	b = binary.LittleEndian.AppendUint32(b, object)
	b = append(b, row[:]...)
	b = append(b, 0, 0, 0, 0)
	b = binary.LittleEndian.AppendUint16(b, 65535)
	b = binary.LittleEndian.AppendUint16(b, owner)
	return append(b, 0, 0, 255, 0, 0)
}
func PickupNotice(object uint32, actor, slot uint16) []byte {
	b := binary.LittleEndian.AppendUint32(nil, object)
	b = binary.LittleEndian.AppendUint16(b, actor)
	b = append(b, make([]byte, 8)...)
	b = binary.LittleEndian.AppendUint16(b, actor)
	b = binary.LittleEndian.AppendUint16(b, slot)
	return append(b, 0)
}

// GoldPickupNotice 是副本内金币拾取完成通知(NOTI39 金币分支)。当前客户端
// 145729190 的金币分支 14572a1c0 对 8 个队伍位**无条件**各读 u8 存在标志(14572a1cf)
// 和 u32 金额(14572a1dd),之后才判断存在标志;存在的成员再读 u8 明细数
// (14572a3b3 本地 / 14572a5b5 他人)。
//
// 明细数必须至少为 1,否则没有头顶金币飘字(2026-09-16 静态链已证明):
//   - 明细数 0 → 14572a591 → 145ed1fe0,其 145eb06b0 把上下文 +0x58/+0x60/+0x68
//     的场景物弱引用初始化为空;145ed1420 在 145ed1f3d 取该弱引用作为飘字源对象,
//     为空时 145f3fb70 在入口 `test rdx,rdx; je` 直接返回,coin01/coin05.ani
//     金币动画与数字(145f3fc00 → 角色 vf0x22e0)根本不会创建;只剩聊天栏文字。
//   - 明细数 ≥1 → 14572a3c3 读 count×u32 明细(键 i+1)和 u32 额外金额,
//     14572a4c5 把场景物 +0x30 的弱引用写入上下文 +0x58,145ed1420 才能取到
//     掉落物坐标(14600d310/3d0/400)并生成飘字。明细键 1 值为 0 时字符串拼接
//     跳过(145ed1a8d),映射[0]=金额-明细和=金额,与金额相等走 0x499 简单文案。
//   - 参考目录 A21 真实抓包(reference/.../DropItemBuilder.cs 117 字节模板)每个
//     队伍位同样是 存在1 + 金额 + 明细数1 + 明细0 + 额外0,与本静态结论一致;
//     这里只引用其语义,对象号/角色号字段和包长按当前 55.9.19.0 客户端读取。
//
// 因此单人结构固定为 6 + (1+4+1+4+4) + 7×5 = 55 字节,delta 供 14572a231 修改
// 货币及 145ed1420 驱动飘字。本地角色按当前实测队伍位 0 投影
// (data/live-party-p1.json:队伍管理器 0x14f097e48 槽 0 = 本地角色,由
// 14635e590 单人重置写入)。
//
// 【§8 防复发锁 / DNF-024/055】禁止改成钱包总额或紧跟op14钱包刷新。旧60字节
// 布局把第0成员金额错读为0;旧19字节和 v66/v67 的 23 字节都少于客户端读取长度,
// 2026-09-16 真实拾取(runtime/diagnostic-v67-20260915-232737 序号119)证实
// 23 字节触发 CMD217 越界报告并断线;v68 的 47 字节(明细数 0)不断线但无飘字
// (runtime/diagnostic-v68-20260915-234217,用户实测)。
func GoldPickupNotice(object uint32, actor uint16, delta uint32) []byte {
	b := binary.LittleEndian.AppendUint32(nil, object)
	b = binary.LittleEndian.AppendUint16(b, actor)
	for partySlot := 0; partySlot < 8; partySlot++ {
		if partySlot == 0 {
			b = append(b, 1)
			b = binary.LittleEndian.AppendUint32(b, delta)
			b = append(b, 1)                           // 明细数 1:进入 14572a3c3 带场景物弱引用的显示路径
			b = binary.LittleEndian.AppendUint32(b, 0) // 明细0(键1)=0:不拼接加成文案
			b = binary.LittleEndian.AppendUint32(b, 0) // 额外金额 0:不走 0xb506 "%d(+%d)"
		} else {
			b = append(b, 0)
			b = binary.LittleEndian.AppendUint32(b, 0) // 不存在的成员仍被无条件读取 u32
		}
	}
	return b
}

// GoldPickupNoticeSize 是当前客户端单人单明细金币通知的固定读取长度。
const GoldPickupNoticeSize = 6 + (1 + 4 + 1 + 4 + 4) + 7*5

func GoldStateUpdate(balance uint32) []byte {
	return ItemList(0, []ItemRecord{GoldRecord(balance)}, false)
}

// Current CN NOTI40 reads actor, world x/y, scene object, one 212-byte item
// record, a scene mode and the owner actor. Gold is template zero and carries
// the discarded amount at record+6.
func GoldDiscardScene(actor, x, y uint16, object uint32, sceneSlot uint16, amount uint32) []byte {
	b := binary.LittleEndian.AppendUint16(nil, actor)
	b = binary.LittleEndian.AppendUint16(b, x)
	b = binary.LittleEndian.AppendUint16(b, y)
	b = binary.LittleEndian.AppendUint32(b, object)
	row := SceneGoldRecord(sceneSlot, amount)
	b = append(b, row[:]...)
	b = append(b, 0)
	return binary.LittleEndian.AppendUint16(b, actor)
}

func GoldDiscardAck(count uint32) []byte {
	b := binary.LittleEndian.AppendUint16([]byte{1, 0}, 0)
	return binary.LittleEndian.AppendUint32(b, count)
}
func ItemMoveAck(fromSpace byte, fromSlot uint16, toSpace byte, toSlot uint16) []byte {
	b := binary.LittleEndian.AppendUint16([]byte{1, fromSpace}, fromSlot)
	b = binary.LittleEndian.AppendUint32(b, 1)
	b = append(b, toSpace)
	b = binary.LittleEndian.AppendUint16(b, toSlot)
	return append(b, 0, 0, 0, 0, 0) // current CN adds u32 before final flag at1456d25f4
}

// Failure19 also has a body:1456d4740/474f/475b/4769/4782/4796
// consume two spaces, two u32, a 13-byte optional record and a flag.
func ItemMoveRefusal(fromSpace, toSpace byte) []byte {
	b := make([]byte, 27)
	b[1] = 2
	b[3] = fromSpace
	b[4] = toSpace
	b[25] = 255
	return b
}

// Current class-0 op36 is the five-u16 fatigue state reader. Persisted state
// keeps used and limit separate; auxiliary/battery fields remain zero until
// their own source rules are implemented.
func FatigueState(used, limit uint16) []byte {
	b := binary.LittleEndian.AppendUint16(nil, used)
	b = binary.LittleEndian.AppendUint16(b, limit)
	b = binary.LittleEndian.AppendUint16(b, 0)
	b = binary.LittleEndian.AppendUint16(b, used)
	return binary.LittleEndian.AppendUint16(b, 0)
}
