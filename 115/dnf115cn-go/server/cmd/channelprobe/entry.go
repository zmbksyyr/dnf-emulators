package main

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"fmt"
	"sort"
	"time"
)

type entryPacket struct {
	Name string
	Kind byte
	ID   uint16
	Body []byte
}

// avatarEntryDelivery / avatarCapacityDelivery 由配置打开(默认都关闭):
//
//	cerashop_avatar_entry_probe    → 进游戏后**第一次心跳(CMD63)之后**把空间 1 已存的时装按 id 14 推给客户端
//	cerashop_avatar_capacity_probe → 同一次也发 id 13 的空间 1 容器行(u8 1 + u16 扩展等级 + u16 条数)
//
// 为什么需要:2026-09-17 实测客户端装扮栏显示 **0/120**,而库里已有 4~5 件时装入库 ——
// 登录时客户端一件都收不到。入口序列里本来只发主背包(空间 0)与已装备(空间 3),
// 空间 1 完全没投递,所以要靠这两个探针补。
//
// **订正(2026-09-17,v88)**:早先记着"id 13 的空间 1 分支只读一个 u16、不读记录"是
// 看漏了 —— `0x14572D934` 读完那个 u16 后会落到共用路径 `0x14572D98B` → `0x14572D9B0`
// (u16 行数)→ `0x14572DB00` 起的行循环。所以列表类型 1 **能带记录**(`AvatarInventoryList`),
// id 14 与 id 13 两条通道都能投递;两条通道的行形状完全相同(224 字节/行)。
//
// 为什么放在"进游戏之后"而不是入口序列里(2026-09-17 三次实测的结论):
//
//	入口序列里推行 → 客户端 0.27~0.29 秒后 `exit=0xC0000409`(安全校验快失败),三次都复现:
//	只推行、容量 120+推行、容量 0+推行。库里的行本身很干净(格位 0..4、耐久 0、与购买时
//	被客户端当场接受的那条同形),记录长度也已按反汇编核对(212 字节 + 类型≤11 多读一个 u32,
//	`0x1472442F0` 是纯 u32 读取)。所以问题不在内容/长度,而在**那一刻空间 1 的容器还没建好**;
//	购买那次之所以没当场崩,是因为用户此前已开过装扮栏/商城预览。
//
// 所以投递改到客户端完全进世界之后,由 main.go 在第一次 CMD63 心跳时发。默认仍关闭:
// 容器前置这条推理**还没被实测证实**,发错形状会崩在"进游戏"这一步。
var avatarEntryDelivery bool
var avatarCapacityDelivery bool

// avatarActorDetailRefresh 打开"场景就绪之后再补发一次带装备段的角色信息包"。
// 取证与时间线见 internal/characters/wallet.go 的 CeraShopAvatarActorDetailRefresh 注释:
// 旧 v94-v98 每行 139 字节少了两个嵌套字段(共 3 字节),不是已证明的纯时序问题。
// 当前按 142 字节时装 / 134 字节普通装备发送完整快照,仍保留场景就绪触发。
var avatarActorDetailRefresh bool

// avatarRowsDelay 是"进游戏"到"投递装扮栏存货"之间的等待,由配置
// `cerashop_avatar_entry_delay`(秒)给出,默认 0(主循环第一圈就发)。
//
// 为什么又把它变成可调:2026-09-17 v91 第一次真的打开入口投递时,0 秒意味着
// 存货行几乎与入口序列同时到客户端 —— 而历史上那次 `0xC0000409` 的现场推论正是
// "那一刻空间 1 的容器还没建好"(见 avatarEntryDelivery 的注释)。给一点等待能让
// 世界先落定(同类的 worn 刷新走的就是 +2.5 秒这条腿),值放配置里,不写死在代码里。
var avatarRowsDelay time.Duration

// avatarRowMode 决定空间 1 的行尾形状,取值见配置 `cerashop_avatar_row_mode`:
//
//	"full"(默认) = 212 + 两段长度前缀块(各一个 u32 0)+ 尾部 u32 = **224 字节**,
//	                即客户端读序取证出来的真形状(`0x145E50B70`/`0x145E50BB0` + `0x145F17180`)。
//	"ext0"        = 212 + 尾部 u32 = 216 字节(2026-09-17 修正前的形状:少 8 字节)。
//	"plain"       = 纯 212 字节(更旧的一版:少 12 字节)。
//
// 后两种只留作 **A/B 对照**(它们都已被客户端原生游标复验判为 overrun,见
// docs/evidence/2026-09-17/noti14-row-shape/README.md),默认是 "full"。
var avatarRowMode = "full"

// avatarChannel 选择把装扮栏存货推给客户端的通道,取配置 `cerashop_avatar_channel`:
//
//	"id14"(默认) = NOTI14 增量(空间 1 一条);三次实测(216/212/120+212)都被客户端在
//	               收到包 51~54 毫秒后以 `0xC0000409` 拒绝 —— 现在按 224 字节/行的真形状
//	               重发(那三次用的都是已知少字节的形状)。
//	"id13"       = NOTI13 的**列表体**(u8 1 + u16 值 + u16 条数 + 记录),正是参考实现(90CN)
//	               用的那一条;本机静态已确认它会落到共用行循环(`0x14572D98B`→`0x14572D9B0`
//	               →`0x14572DB00`),所以同样能带记录。
var avatarChannel = "id14"

// avatarRowLimit 限制一次投递几行(0 = 全部)。用配置 `cerashop_avatar_row_limit` 设。
// 起因:购买那次被客户端**接受**的投递只带一行,而库里同一模板有重复(628002 买过 4 次),
// 如果客户端按部位维护固定结构,同一部位来多次就可能越界快失败(0xC0000409 的典型成因)。
var avatarRowLimit int

// avatarBatch 为真时把所有行塞进一条 id 14 包。默认 false 保留逐件发送;
// 同模板不同格位是独立实例,两条通道均不得按模板去重。
var avatarBatch bool

// deliverAvatarInventory 把该角色装扮栏(空间 1)里已存的时装推给客户端:先(可选)一条
// id 13 的容器行,再一条 id 14 的存货行。行形状与读序的证据见 gamewire.SpaceItemUpdate /
// gamewire.AvatarInventoryInit 的注释;为什么放在进游戏之后见上面的说明。
func deliverAvatarInventory(store *characters.Store, role int64, send func(kind byte, id uint16, payload []byte) error) error {
	items, err := store.Items(context.Background(), role)
	if err != nil {
		return err
	}
	rows := make([]gamewire.SpaceRow, 0, len(items))
	for _, item := range items {
		if item.Space != 1 {
			continue
		}
		// 存档以空间+格位区分独立实例。旧 seen[template] 把多次购买的同款
		// 隐藏成一件,与真实持有不一致。历史多行失败发生在行形状仍缺字节时,
		// 不能据此丢弃合法实例;保留当前224字节行与逐件发送,仅去掉过滤。
		row := gamewire.SpaceRow{Record: gamewire.StoredItemRecord(item)}
		// 空间 1 的行必须是 212 + 两段长度前缀块(各 4 字节)+ 尾部 u32 = 224 字节:
		// 两段块按空间无条件读(`0x145E50B70`/`0x145E50BB0` 的 r8d==1 分支),
		// 尾部 u32 按物品表类型 ≤ 11 读(`0x145F17180`)。缺任何一段都会让客户端把
		// 后面记录的字节当成"块长度"读走。取证见 gamewire.SpaceRow / SpaceItemUpdate。
		switch avatarRowMode {
		case "plain":
			// 最旧的一版:纯 212(缺 12 字节)。
		case "ext0":
			row.TableTypeAtMostEleven = true
			row.SuppressBlocks = true
		default:
			row.TableTypeAtMostEleven = true
		}
		rows = append(rows, row)
	}
	if avatarRowLimit > 0 && len(rows) > avatarRowLimit {
		rows = rows[:avatarRowLimit]
	}
	if avatarCapacityDelivery {
		// 空间 1 容器行:u8 空间号 + u16 值 + u16 条数(0、不带行)。读序见 gamewire.AvatarInventoryInit。
		// 值 0 = "没买过扩展"(参考实现里 list1 的 AvatarExpansion 初值)。
		if err := send(0, 13, gamewire.AvatarInventoryInit(0)); err != nil {
			return err
		}
	}
	if !avatarEntryDelivery {
		// 存货行只在开了 avatarEntryDelivery 时才推:容器行要能单独试,不然崩了分不清是谁的错。
		return nil
	}
	// Login is a restore, not an acquisition. NOTI14 inserts new objects and
	// emits the obtained-item chat message; NOTI13 restores the complete saved
	// list including duplicate templates, and an empty list clears stale state.
	return send(0, 13, gamewire.AvatarInventoryList(0, rows))
}

// vaultContents 是进游戏时要下发的个人金库状态:容量来自存档(或本地初始策略),
// 存货来自 characters.Store.Vault。容量必须真实下发 —— 客户端 0x146d87c50 用它
// 换算库存等级,等级 0 会让名字表索引越界(见 gamewire.PersonalVault 的取证)。
type vaultContents struct {
	Capacity uint16
	Items    []characters.Item
}

func withInventory(plan []entryPacket, items []characters.Item, level byte, xp uint64, vault vaultContents, pointsets ...[2]uint16) []entryPacket {
	var bag []gamewire.ItemRecord
	for _, i := range items {
		row := gamewire.StoredItemRecord(i)
		if i.Space == 0 {
			bag = append(bag, row)
		}
	}
	// 已穿时装要进 actor_detail 的"装备信息"段(下面 withAvatarEquipment)。
	//
	// **默认关闭**:v94 打开这条通道后实测客户端卡死——进游戏后心跳全停、线程全在等、
	// 窗口不响应(见 docs/BUG清单.md DNF-090)。这里保留代码与离线复验工具
	// (`userinfo_cursor_oracle.py`),换一条投递通道再打开。
	var wornAvatars []gamewire.WornAvatar
	if actorDetailWornAvatars {
		wornAvatars = wornAvatarsFor(items)
	}
	// 已装备(空间 3)那一包**不能**用 gamewire.ItemList(3,…):它一律写 212 字节,
	// 而空间 3 里可能有**已装备的时装**(物品表类型 ≤ 11),那条行是 224 字节。
	// 逐行判定见 spaceRowsFor(itemclass.go),行形状的机器码复验见
	// docs/evidence/2026-09-17/noti14-row-shape/README.md。
	worn := spaceRowsFor(items, 3)
	// 金库(空间 2)的存货单独传入:可堆叠物在 vault_stackables,不在 Items() 的
	// 两条查询里,所以不能靠上面的循环顺手捞到。
	vaultRows := make([]gamewire.ItemRecord, 0, len(vault.Items))
	for _, i := range vault.Items {
		vaultRows = append(vaultRows, gamewire.StoredItemRecord(i))
	}
	var out []entryPacket
	// 56.5 first-entry path: only the statically checked core plus the native
	// empty-vault NOTI13 are emitted. The old full bag, worn NOTI14 and NOTI37
	// experience packets have not been checked against the 56.5 readers. They
	// stay quarantined instead of being queued as deferredBirth after loading.
	for _, p := range plan {
		if p.Name == "actor_detail" && gamewire.IsEntry565ActorDetail(p.Body) {
			for _, q := range plan {
				out = append(out, q)
				if q.Name == "actor_basic" {
					out = append(out, entryPacket{"personal_vault_initialized", 0, 13, gamewire.PersonalVault(vault.Capacity, vaultRows)})
				}
			}
			return out
		}
	}
	for _, p := range plan {
		// The XP spill and worn-equipment splice below belong to the legacy
		// 55.9 actor_detail layout. A 56.5 structural body keeps @259 inside its
		// still-unmapped 252-byte blob; writing there would corrupt it.
		if p.Name == "actor_detail" && !gamewire.IsEntry565ActorDetail(p.Body) && len(p.Body) >= 267 {
			p.Body = append([]byte(nil), p.Body...)
			//145a8e6a3 consumes the cumulative XP at body259 before
			//NOTI37 compares the new total against the current actor.
			binary.LittleEndian.PutUint64(p.Body[259:], xp)
			p.Body = withAvatarEquipment(p.Body, wornAvatars)
		}
		out = append(out, p)
		if p.Name == "actor_basic" {
			out = append(out, entryPacket{"personal_vault_initialized", 0, 13, gamewire.PersonalVault(vault.Capacity, vaultRows)})
		}
		if p.Name == "actor_detail" {
			// CN NOTI13 calls145eb7fd0(3), which returns no inventory manager.
			// Body slots are handled by NOTI14's actor-equipment branch instead.
			// 时装(空间 1)不在这里发:入口那一刻空间 1 的容器还没建好,实测必崩
			// (见 avatarEntryDelivery 的注释)。投递改到进游戏后的第一次心跳。
			out = append(out,
				entryPacket{"inventory_restored", 0, 13, gamewire.ItemList(0, bag, true)},
				entryPacket{"worn_restored", 0, 14, gamewire.SpaceItemUpdate(3, worn)})
		}
	}
	var points [2]uint16
	if len(pointsets) > 0 {
		points = pointsets[0]
	}
	return append(out, entryPacket{"experience_restored", 0, 37, gamewire.ExperiencePoints(level, xp, points)})
}

// actor_detail(0x145a91b80)正文里"装备信息"那一段的起点与为空时的长度。
//
// 偏移不是猜的:同一份 611 字节入口正文过原生游标复验(`userinfo_cursor_oracle.py`
// mode 1)后,读取序列的段落边界是——
//
//	362  u8                        装备段之前那个独立字段
//	363  u8 条数                    ← 装备段起点
//	364  u32 / 368 u8 / 369 8 字节 / 377 u8   空装备段的固定 14 字节尾部
//	378  u16 + u8 + 8 + u32 + u32  切换背包 / 辅助 / 两个字段(19 字节)
//	397  u8(255)→ 之后的技能段落
//
// 所以空装备段正好 15 字节,塞 n 件时装后是 `1 + n*142 + 14` 字节。
// v99 订正了旧 oracle 漏掉的两个嵌套读包函数,每行多读 u16+u8。
const (
	actorDetailEquipmentOffset = 363
	actorDetailEquipmentEmpty  = 15
)

// actorDetailWornAvatars 是"入场 actor_detail 的装备信息段带已穿时装"这条实验通道的
// 总开关。2026-09-17 打开后客户端卡死(见 DNF-090),所以默认 false —— 打开它之前
// 必须先找到不会卡死的投递时机。
const actorDetailWornAvatars = false

// wornAvatarsFor 把存档里"已穿(空间 3)的时装"编成 actor_detail 装备段要的行。
//
// 只收**部位号认得出来**的时装:拿不到部位号的行宁可不发 —— 客户端会拿行首那个
// 字节去选槽位,发错号等于把装扮塞进别的部位(参考实现也只为时装部位建这一种行)。
func wornAvatarsFor(items []characters.Item) []gamewire.WornAvatar {
	rows := make([]gamewire.WornAvatar, 0, len(items))
	for _, item := range items {
		if item.Space != 3 {
			continue
		}
		part, ok := avatarPartIndex(item.Template)
		if !ok {
			continue
		}
		rows = append(rows, gamewire.WornAvatar{
			Part:       part,
			Template:   item.Template,
			Instance:   avatarInstance(item.ID),
			Durability: item.Durability,
		})
	}
	sort.Slice(rows, func(i, j int) bool { return rows[i].Part < rows[j].Part })
	return rows
}

// avatarInstance projects the SQLite item identity into the u32 instance
// field consumed by the actor-detail avatar constructor.  Item IDs are
// autoincremented by the live store; refusing values outside the client wire
// range leaves the old zero sentinel instead of wrapping a different item.
func avatarInstance(id int64) uint32 {
	if id <= 0 || uint64(id) > uint64(^uint32(0)) {
		return 0
	}
	return uint32(id)
}

// withAvatarEquipment 把入口正文里那段空的"装备信息"换成真实的已穿时装。
//
// 这一段曾经恒为空,后果是客户端进游戏时认为身上一件装备都没有:装扮栏 11 个身位格
// 全空(人物模型却因为 NOTI14 空间 3 那包正常显示外观)、从装扮栏往身位格拖时客户端
// 报 `to_id=0` 被服务端以 `stale destination equipment` 拒掉。取证与验收见
// docs/BUG清单.md 的 DNF-090。
func withAvatarEquipment(body []byte, rows []gamewire.WornAvatar) []byte {
	if gamewire.IsEntry565ActorDetail(body) {
		// @363 belongs to the legacy variable-length detail body. In the 56.5
		// 408-byte frame it is inside the unmapped 252-byte blob.
		return body
	}
	if len(body) < actorDetailEquipmentOffset+actorDetailEquipmentEmpty {
		return body
	}
	out := make([]byte, 0, len(body)+len(rows)*gamewire.WornAvatarRowSize)
	out = append(out, body[:actorDetailEquipmentOffset]...)
	out = append(out, gamewire.AvatarEquipmentSection(rows)...)
	out = append(out, body[actorDetailEquipmentOffset+actorDetailEquipmentEmpty:]...)
	return out
}

// Prepare every packet before sending the first. Palette entries outside the
// visible hotbar retain all learned skills until source shortcut policy is
// recovered; no passive/system skill is silently turned into a combat button.
// prepareEntry keeps the historical 1/10 namespace identity for legacy tools and
// tests. Live entry uses prepareEntryFor with the connection's actual identity.
func prepareEntry(r characters.Role, state characters.InitialState, c catalog.Starter, hotbar catalog.Hotbar, layouts ...characters.SkillLayout) ([]entryPacket, error) {
	return prepareEntryFor(1, 10, 0, r, state, c, hotbar, layouts...)
}

// prepareEntryFor builds the entry plan with the namespace identity (serverID,
// channelID, channelType) that the connection's CHANNELINFO and actor packets
// also carry. NOTI2435 overwrites the client's current server/channel globals
// with these values; they must match the actor namespace or the local actor is
// not registered. channelType is the channel row's declared type; 0 keeps the
// historic fixture shape used by prepareEntry.
func prepareEntryFor(serverID, channelID, channelType uint32, r characters.Role, state characters.InitialState, c catalog.Starter, hotbar catalog.Hotbar, layouts ...characters.SkillLayout) ([]entryPacket, error) {
	if state.BirthStage != "pending" && state.BirthStage != "complete" {
		return nil, fmt.Errorf("entry for progressed birth state not implemented")
	}
	p, e := c.Profession(r.Profession)
	if e != nil {
		return nil, e
	}
	if state.PresetApplied && state.Preset != r.Growth {
		return nil, fmt.Errorf("persisted growth does not match creation branch")
	}
	route, e := c.TutorialFor(p.Job, 0)
	if e != nil {
		return nil, e
	}
	// 56.5.15.0 uses three new outer layouts. The legacy 55.9 builders remain
	// available for old tools and fixtures, but this is the sole entry path.
	namespace, e := gamewire.NamespaceInitialization565(serverID, channelID, channelType)
	if e != nil {
		return nil, e
	}
	selectBody, e := characters.SelectSuccess565Completed(r, state.BirthStage == "complete")
	if e != nil {
		return nil, e
	}
	basic, e := gamewire.UserInfoBasic565(uint16(r.ID), r.Name, r.Profession, r.Growth, r.Level)
	if e != nil {
		return nil, e
	}
	var layout characters.SkillLayout
	if len(layouts) > 0 {
		layout = layouts[0]
	}
	trees, e := entrySkillTrees(p, state, hotbar, layout)
	if e != nil {
		return nil, e
	}
	detail, e := gamewire.UserInfoAddition565(uint16(r.ID), p.Attributes, trees)
	if e != nil {
		return nil, e
	}
	skills, e := gamewire.SkillInfo(r.Level, trees, state.RemainingSP)
	if e != nil {
		return nil, e
	}
	complete := binary.LittleEndian.AppendUint32(nil, uint32(r.ID)) // CN 145757de0: CharNo
	placement := gamewire.UserArea(uint16(r.ID), route.Town, route.Area, route.X, route.Y)
	area := gamewire.AreaUsers(uint16(r.ID), route.Town, route.Area, route.X, route.Y)
	return []entryPacket{{"namespace_identity", 0, 2435, namespace}, {"selection", 1, 4, selectBody}, {"actor_basic", 0, 2, basic}, {"actor_placement", 0, 23, placement}, {"area_actor_binding", 0, 24, area}, {"actor_detail", 0, 2, detail}, {"initial_skills", 0, 19, skills}, {"world_initialization_complete", 0, 124, complete}}, nil
}
