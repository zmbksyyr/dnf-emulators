package catalog

// ItemResolver 是"按物品模板号解析固有属性(种类/是否可堆叠/堆叠上限)"的**唯一入口**。
//
// 为什么要收成一处:同一个问题(这件模板号是什么东西?)在城镇里被问了很多次 —— 背包内
// 整理、穿脱装备、穿脱时装、金库存取、开箱、出售结算。之前 channelprobe 里那段闭包只查
// **两层**(游戏目录 → NPC 商店目录),商城来的东西既不在 gameplay.json(只收录怪物掉落
// 与任务奖励),也一般不在 NPC 商店货架上,于是查不到就返回 false。
//
// 后果是实测出来的(2026-09-17):商城买的武器装扮 412600241 拖到身上时被自己的服务端
// 拒掉 —— `item_move_rejected: "space 1/3 move source is not an avatar (kind \"\")"`,
// 玩家看到的就是"装扮栏里有这件时装,但穿不上"。而那件时装自己的 PVF 脚本里明明写着
// `[equipment type] [weapon avatar]`,只是没人去问商城目录。
//
// 三层的顺序是"信息量从多到少":游戏目录(带掉落/奖励投影)→ NPC 商店目录 → 商城目录。
// 三层都查不到就返回 false,调用方按"不支持"处理,不编默认值。
type ItemResolver struct {
	Gameplay Gameplay
	Shops    *Shops
	CeraShop CeraShop

	// ceraItem 是 CeraShop.ItemIndex() 的结果,装载时算一次,避免热路径上每次重建。
	ceraItem map[uint32]CeraShopProduct
}

// NewItemResolver 装好三层目录并按物品模板号建好商城索引。
func NewItemResolver(gameplay Gameplay, shops *Shops, ceraShop CeraShop) ItemResolver {
	return ItemResolver{
		Gameplay: gameplay,
		Shops:    shops,
		CeraShop: ceraShop,
		ceraItem: ceraShop.ItemIndex(),
	}
}

// Item 按模板号给出物品固有属性。商城那一层只回填 Item 里那几个"与来源无关"的字段
// (ID/Kind/Stackable/StackLimit):商城的 [value]/耐久/等级要求不在本轮判定路径上,
// 与旧闭包保持逐字段一致,不在修复里顺带改变别处的行为。
func (r ItemResolver) Item(template uint32) (Item, bool) {
	if item, ok := r.Gameplay.Items[template]; ok {
		return item, true
	}
	if r.Shops != nil {
		if row, ok := r.Shops.ItemByTemplate(template); ok {
			return Item{ID: row.Template, Kind: row.Kind, Stackable: row.Stackable, StackLimit: row.StackLimit}, true
		}
	}
	if p, ok := r.ceraItem[template]; ok {
		return Item{ID: p.ItemID, Kind: p.Kind, Stackable: p.Stackable, StackLimit: p.StackLimit}, true
	}
	return Item{}, false
}

// CeraItem 按模板号给出商城商品行(需要商品号/区段/脚本路径时用;只要固有属性用 Item)。
func (r ItemResolver) CeraItem(template uint32) (CeraShopProduct, bool) {
	p, ok := r.ceraItem[template]
	return p, ok
}
