package catalog

import (
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"os"
	pathpkg "path"
	"sort"
	"strings"
)

// 当前 PVF 的 NPC 商店定义。
//
// 取证:`list/itemshop.lst` 把商店号映射到 `ItemShop/*.shp`,例如 `2` →
// `ItemShop/EquipmentShop1.shp`。每个 .shp 的文法(本机 55.9.19.0 的
// Script.inner.pvf 实读)是:
//
//	[NPC] <npc 号>
//	[type] [<xx> shop]
//	[sell info]
//	  ([tab] <字符串号>
//	   [sell item list]
//	     ([item] <格号> [index] <物品模板号> [/item])*
//	   [/sell item list]
//	   [/tab])*
//	[/sell info]
//	[message] <字符串号>
//
// 2026-09-16 实测:客户端在西海岸武器店按下购买时发的 CMD21 是
// `itemIndex=3161, data=1, shopIndex=2, npcIndex=1, packetType=7, slotId=1`,
// 而 `ItemShop/EquipmentShop1.shp` 正是 `[NPC] 1`,其 `[item] 1 [index] 3161`。
// 因此 shopIndex 是 itemshop.lst 的商店号、npcIndex 是 [NPC]、slotId 是
// [item] 的格号、itemIndex 是该格的模板号,三者必须同时对上才成交。
type ShopItem struct {
	PurchaseMaterials []QuestMaterial
	PurchasePending   string
	Slot              uint32
	Template          uint32
	Price             uint32
	Value             uint32
	Kind              string
	Durability        uint16
	Stackable         bool
	StackLimit        uint32
	MinimumLevel      int32
	Script            string
	// Booster 是 [booster] 类"开箱"道具的随机奖励表(当前 PVF 的
	// `[booster info]` 里"头字段 + 每组 (物品模板号, 权重, 数量)")。
	Booster []BoosterEntry `json:",omitempty"`
	// NeedMaterial 是使用时额外消耗的材料模板号与数量([need material]);
	// 0 表示这件开箱道具不额外收材料。
	NeedMaterial      uint32 `json:",omitempty"`
	NeedMaterialCount uint32 `json:",omitempty"`
	// BuyOpened 对应脚本里的 `[buy opened booster]`:这类箱子的开箱发生在**购买时**
	// (商店成交即开),把它放进背包再双击客户端不会理睬(2026-09-16 实测:
	// 双击后客户端一个包都没发)。
	BuyOpened bool `json:",omitempty"`
	// Expires 是 `[expiration date]` 的原文;过期物品客户端不会允许使用。
	Expires string `json:",omitempty"`
}

// BoosterEntry 是开箱表里的一条:开出的物品、数量与抽取权重。
type BoosterEntry struct {
	Template uint32 `json:"template"`
	Weight   uint32 `json:"weight"`
	Count    uint32 `json:"count"`
}

type ShopTab struct {
	Label int32
	Items []ShopItem
}

type Shop struct {
	ID      uint32
	NPC     int32
	Kind    string
	Path    string
	SHA256  string
	Message int32
	Tabs    []ShopTab
	Pending []string `json:",omitempty"`
}

type Shops struct {
	Source pvf.ArchiveSnapshot
	Shops  map[uint32]Shop
	// Items 只为"开箱奖励"这类不在本目录货架上的模板补定义(种类/可堆叠/堆叠上限/
	// 耐久/[value]),来源与货架物品完全相同——同一个 resolve() 读同一份 PVF。
	Items map[uint32]ShopItem `json:",omitempty"`

	byTemplate map[uint32]ShopItem
}

// ItemByTemplate 按模板号给出"物品本身"的属性(种类、是否可堆叠、堆叠上限、[value]),
// 用于不在游戏目录里的物品——最典型的是商店买来的可堆叠材料与开箱道具开出的奖励:
// 它们既不在 gameplay.json(只收录怪物掉落/任务奖励涉及的两千多件)里,又需要参与
// 背包整理与出售的价格结算。
//
// 同一模板可能出现在多个商店的多个格位,这里只取与商店无关的固有字段;成交价
// [price] 是商店相关的,调用方必须按请求所属商店的格位取,不能用本函数。
func (s *Shops) ItemByTemplate(template uint32) (ShopItem, bool) {
	if s.byTemplate == nil {
		s.byTemplate = map[uint32]ShopItem{}
		ids := make([]uint32, 0, len(s.Shops))
		for id := range s.Shops {
			ids = append(ids, id)
		}
		sort.Slice(ids, func(i, j int) bool { return ids[i] < ids[j] })
		for _, id := range ids {
			for _, tab := range s.Shops[id].Tabs {
				for _, row := range tab.Items {
					if _, seen := s.byTemplate[row.Template]; seen {
						continue
					}
					s.byTemplate[row.Template] = row
				}
			}
		}
		for template, row := range s.Items {
			if _, seen := s.byTemplate[template]; !seen {
				s.byTemplate[template] = row
			}
		}
	}
	v, ok := s.byTemplate[template]
	return v, ok
}

// Item 找出某商店某格的商品;商店号、NPC 号、格号与模板号必须全部一致。
func (s Shops) Item(shop uint32, npc int32, slot, template uint32) (ShopItem, error) {
	d, ok := s.Shops[shop]
	if !ok {
		return ShopItem{}, fmt.Errorf("shop %d is absent from the current PVF", shop)
	}
	if d.NPC != npc {
		return ShopItem{}, fmt.Errorf("shop %d belongs to npc %d, not %d", shop, d.NPC, npc)
	}
	for _, tab := range d.Tabs {
		for _, item := range tab.Items {
			if item.Slot == slot && item.Template == template {
				return item, nil
			}
		}
	}
	return ShopItem{}, fmt.Errorf("shop %d has no slot %d holding item %d", shop, slot, template)
}

func LoadShops(path, source string) (Shops, error) {
	var s Shops
	b, e := os.ReadFile(path)
	if e != nil {
		return s, e
	}
	if e = json.Unmarshal(b, &s); e != nil {
		return s, e
	}
	if s.Source.Checksum != source || len(s.Shops) == 0 {
		return s, fmt.Errorf("shop source mismatch")
	}
	return s, nil
}

func ImportShops(a *pvf.Archive) (Shops, error) {
	out := Shops{Source: a.Snapshot(), Shops: map[uint32]Shop{}}
	raw, e := a.Tokens("list/itemshop.lst")
	if e != nil {
		return out, e
	}
	index, e := IndexedPaths(raw)
	if e != nil {
		return out, e
	}
	raw, e = a.Tokens("list/equipment.lst")
	if e != nil {
		return out, e
	}
	equipment, e := IndexedPaths(raw)
	if e != nil {
		return out, e
	}
	raw, e = a.Tokens("list/stackable.lst")
	if e != nil {
		return out, e
	}
	stackables, e := IndexedPaths(raw)
	if e != nil {
		return out, e
	}
	cache := map[uint32]ShopItem{}
	resolve := func(template uint32) (ShopItem, string) {
		if v, ok := cache[template]; ok {
			return v, ""
		}
		v := ShopItem{Template: template}
		path, stackable := equipment[template], false
		if path == "" {
			path, stackable = stackables[template], true
		}
		if path == "" {
			cache[template] = v
			return v, fmt.Sprintf("item %d is absent from the source index", template)
		}
		s, err := ResolveScript(a, path)
		if err != nil {
			cache[template] = v
			return v, fmt.Sprintf("item %d script %s: %v", template, path, err)
		}
		v.Script, v.Stackable = path, stackable
		number := func(tag string) (int32, bool) {
			rows := section(s.Cells, tag)
			if len(rows) != 1 || rows[0].Type != 0 {
				return 0, false
			}
			return rows[0].Value, true
		}
		note := ""
		if n, ok := number("[price]"); ok && n >= 0 {
			v.Price = uint32(n)
		} else {
			note = fmt.Sprintf("item %d at %s has no usable [price]", template, path)
		}
		// [value] 是出售(回购)单价,与 [price] 分开记:出售路径按物品自身的
		// [value] 结算,商店只提供成交价 [price]。
		if n, ok := number("[value]"); ok && n >= 0 {
			v.Value = uint32(n)
		}
		// 背包整理/穿脱要按物品种类判断能放哪个格位。`[stackable type]` 段里是
		// `[waste] 4`、`[material] 0` 这种"标签 + 数字"两个 cell,取第一个标签;
		// 装备用 `[equipment type]`(如 `[shoes] 14`)。
		if rows := section(s.Cells, "[stackable type]"); len(rows) >= 1 && rows[0].Type == 6 {
			v.Kind = rows[0].Text
		} else if rows := section(s.Cells, "[equipment type]"); len(rows) >= 1 && rows[0].Type == 6 {
			v.Kind = rows[0].Text
		}
		if n, ok := number("[minimum level]"); ok {
			v.MinimumLevel = n
		}
		if n, ok := number("[durability]"); ok && n >= 0 && n <= 65535 {
			v.Durability = uint16(n)
		}
		if stackable {
			if n, ok := number("[stack limit]"); ok && n > 0 {
				v.StackLimit = uint32(n)
			}
		}
		// 开箱道具的随机奖励表。当前 PVF 的 `[booster]` 类型把数据放在
		// `[booster info]` 段后的第一个纯数字块里,形状实测为:
		//   头字段 1 个,随后每 3 个一组 (物品模板号, 权重, 数量)
		// 样本(2026-09-16 量取,全部吻合):
		//   stackable/10315001/10315650.stk            `1 10315765 10000 1`
		//   stackable/10315001/10315674.stk            `1 2 10000 7000`
		//   stackable/10315001/10315692.stk            `1 2 10000 700`
		//   stackable/10315001/10315651.stk            `1 2 10000 7`
		//   stackable/event/.../chn_unique_jar.stk     `1` + 100×(模板, 2420, 1)
		// 头字段的含义未取证,解析时跳过;不把它当数据。
		for i, t := range s.Cells {
			if t.Type != 3 || !strings.EqualFold(t.Text, "[booster info]") {
				continue
			}
			start := i + 1
			for start < len(s.Cells) && s.Cells[start].Type != 0 {
				start++
			}
			end := start
			for end < len(s.Cells) && s.Cells[end].Type == 0 {
				end++
			}
			nums := s.Cells[start:end]
			if len(nums) >= 4 && (len(nums)-1)%3 == 0 {
				for n := 1; n+2 < len(nums); n += 3 {
					templateID, weight, amount := nums[n].Value, nums[n+1].Value, nums[n+2].Value
					if templateID <= 0 || amount <= 0 || weight < 0 {
						continue
					}
					v.Booster = append(v.Booster, BoosterEntry{Template: uint32(templateID), Weight: uint32(weight), Count: uint32(amount)})
				}
			} else if len(nums) > 0 {
				note = fmt.Sprintf("item %d at %s has an unparsed booster table (%d values)", template, path, len(nums))
			}
			break
		}
		// 使用时要额外消耗的材料:[need material] <模板> <数量>。
		if rows := section(s.Cells, "[need material]"); len(rows) >= 2 && rows[0].Type == 0 && rows[1].Type == 0 && rows[0].Value > 0 && rows[1].Value > 0 {
			v.NeedMaterial = uint32(rows[0].Value)
			v.NeedMaterialCount = uint32(rows[1].Value)
		}
		// 购买即开标记与过期时间:两者都决定客户端会不会本地拦住"背包里使用"。
		for _, c := range s.Cells {
			if c.Type == 3 && strings.EqualFold(c.Text, "[buy opened booster]") {
				v.BuyOpened = true
			}
		}
		if rows := section(s.Cells, "[expiration date]"); len(rows) >= 1 {
			if rows[0].Text != "" {
				v.Expires = strings.TrimSpace(rows[0].Text)
			} else {
				v.Expires = fmt.Sprint(rows[0].Value)
			}
		}
		v.PurchaseMaterials, err = ShopMaterialCost(s)
		if err != nil {
			v.PurchasePending = err.Error()
		}
		cache[template] = v
		return v, note
	}
	for id, path := range index {
		s, err := ReadScript(a, path)
		if err != nil {
			// 本版本有一批"重制版"商店文件只以 `(r)原名` 存在(例:`list/itemshop.lst`
			// 的 15 指向 ItemShop/EquipmentShop7.shp,包里只有 itemshop/(r)equipmentshop7.shp)。
			// 2026-09-16 实测:客户端商店 15 发的 itemIndex/格号与该 (r) 文件的
			// [NPC] 2、[item] 9 → 400330062、[item] 18 → 2680329 完全一致,所以按
			// `(r)` 前缀回退是读取当前 PVF 的真实内容,不是补值。
			if dir, base := pathpkg.Split(path); base != "" {
				fallback := pathpkg.Join(dir, "(r)"+base)
				if alt, altErr := ReadScript(a, fallback); altErr == nil {
					s, err, path = alt, nil, fallback
				}
			}
		}
		if err != nil {
			// 事件/活动商店可能引用已经不在本包里的文件;记下缺口,不让整份目录失败。
			out.Shops[id] = Shop{ID: id, Path: path, Pending: []string{err.Error()}}
			continue
		}
		shop := Shop{ID: id, Path: path, SHA256: s.SHA256}
		var tab *ShopTab
		pendingSlot, hasSlot := uint32(0), false
		for i := 0; i < len(s.Cells); i++ {
			c := s.Cells[i]
			if c.Type != 3 {
				continue
			}
			value := func() (int32, bool) {
				if i+1 < len(s.Cells) && s.Cells[i+1].Type == 0 {
					i++
					return s.Cells[i].Value, true
				}
				return 0, false
			}
			switch strings.ToLower(c.Text) {
			case "[npc]":
				if n, ok := value(); ok {
					shop.NPC = n
				}
			case "[type]":
				if i+1 < len(s.Cells) && s.Cells[i+1].Type == 6 {
					i++
					shop.Kind = s.Cells[i].Text
				}
			case "[message]":
				if n, ok := value(); ok {
					shop.Message = n
				}
			case "[tab]":
				shop.Tabs = append(shop.Tabs, ShopTab{})
				tab = &shop.Tabs[len(shop.Tabs)-1]
				if n, ok := value(); ok {
					tab.Label = n
				}
			case "[sell item list]":
				if tab == nil {
					shop.Tabs = append(shop.Tabs, ShopTab{})
					tab = &shop.Tabs[len(shop.Tabs)-1]
				}
			case "[item]":
				if n, ok := value(); ok && n >= 0 {
					pendingSlot, hasSlot = uint32(n), true
				}
			case "[index]":
				n, ok := value()
				if !ok || !hasSlot || n <= 0 || tab == nil {
					hasSlot = false
					continue
				}
				hasSlot = false
				row, note := resolve(uint32(n))
				row.Slot = pendingSlot
				tab.Items = append(tab.Items, row)
				if note != "" {
					shop.Pending = append(shop.Pending, note)
				}
			}
		}
		out.Shops[id] = shop
	}
	if len(out.Shops) == 0 {
		return out, fmt.Errorf("no shops imported")
	}
	// 开箱道具的奖励物品通常不在任何货架上,但开出后要落进背包:这里用同一个
	// resolve() 把它们在 PVF 里的定义一并取齐,否则使用时会因"查不到种类/页码"被拒。
	out.Items = map[uint32]ShopItem{}
	for _, shop := range out.Shops {
		for _, tab := range shop.Tabs {
			for _, row := range tab.Items {
				for _, entry := range row.Booster {
					if _, done := out.Items[entry.Template]; done {
						continue
					}
					reward, note := resolve(entry.Template)
					if note != "" {
						shop.Pending = append(shop.Pending, "booster reward: "+note)
					}
					out.Items[entry.Template] = reward
				}
			}
		}
	}
	return out, nil
}
