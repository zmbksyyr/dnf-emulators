package catalog

import (
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"os"
	"sort"
	"strings"
)

// CeraShopProduct 是 (r)cerashop.etc 里的一行商品:商品号、物品、数量与 Cera(点券) 价。
//
// 取证(2026-09-16):参考 90CN 服务端的 cerashop 目录读 `etc/cerashop.etc`,按区段用不同行宽
// 解析(普通商品行 9 个 token、package 行 11 个 token,Cera 价位置两组不同)。本机 PVF 里
// 同名文件带 `(r)` 前缀(`etc/(r)cerashop.etc`),区段名与 90CN 一致;实测本机
// `[package]` 33 token = 3 行 × 11、`[season package]` 99 token = 9 行 × 11,
// `106976 → 物品 490720175、价 2280`,而客户端实际购买请求里的商品号正是 106976。
// 行宽不能整除的区段一律记进 Pending,不猜。
type CeraShopProduct struct {
	CommodityID uint32
	ItemID      uint32
	Count       uint32
	GoldPrice   uint32
	CeraPrice   uint32
	Section     string
	// 商品物品自身的属性,来自它自己的 PVF 脚本([stackable type]/[equipment type]、
	// [stack limit]、[expiration date]);商城物品不在掉落/任务/商店目录里,所以落位判定
	// 必须看这里的定义,不能回头查那两个目录。
	Kind       string `json:",omitempty"`
	Stackable  bool   `json:",omitempty"`
	StackLimit uint32 `json:",omitempty"`
	Script     string `json:",omitempty"`
	Expires    string `json:",omitempty"`
}

type CeraShop struct {
	Source   pvf.ArchiveSnapshot
	Products map[uint32]CeraShopProduct
	// Pending 记录"区段存在但语法没对上"的地方,便于后续按真实 PVF 补,而不是猜。
	Pending []string
}

// ceraShopSections 给出"区段名 → 行宽、Cera 价 token 下标、数量下标(-1 = 该家族没有数量列)"。
//
// 全部按当前 PVF 的 cell 结构实测(`cmd/_scratch_cerashop2` 逐区段打印):
//   - 9 个 token 的普通商品家族:`商品号 物品 数量 金币价 点券价 Cera价 <文字标签> …`,
//     `[avatar]` 350019 cell = 38891 行 × 9、`[coin]` 54 = 6×9、`[item]` 198 = 22×9 …
//   - 11 个 token 的 package 家族:`商品号 物品 金币价 … Cera价 <文字标签> …`,
//     `[season package]` 99 = 9×11、`[package]` 33 = 3×11、`[community package]` 418 = 38×11。
//
// **文字 cell 也算一个 token**(类型 6):只数数字 cell 会让这些区段的行宽永远除不尽
// (`[package]` 30 个数 vs 33 个 token、`[season package]` 90 vs 99 —— 差的就是每行那个标签 cell)。
var ceraShopSections = map[string][3]int{
	"[avatar]":                       {9, 5, 2},
	"[avatar cube]":                  {9, 5, 2},
	"[avatar dye]":                   {9, 5, 2},
	"[coin]":                         {9, 5, 2},
	"[creature]":                     {9, 5, 2},
	"[extend]":                       {9, 5, 2},
	"[item]":                         {9, 5, 2},
	"[item etc]":                     {9, 5, 2},
	"[item event]":                   {9, 5, 2},
	"[item event second category]":   {9, 5, 2},
	"[item event third category]":    {9, 5, 2},
	"[item mod or ext]":              {9, 5, 2},
	"[item second]":                  {9, 5, 2},
	"[material]":                     {9, 5, 2},
	"[premium]":                      {9, 5, 2},
	"[recoveryitem]":                 {9, 5, 2},
	"[selectable character premium]": {9, 5, 2},
	"[visual]":                       {8, 5, 2},
	"[package]":                      {11, 4, -1},
	"[season package]":               {11, 4, -1},
	"[regular package]":              {11, 4, -1},
	"[community package]":            {11, 4, -1},
	"[package pass]":                 {11, 4, -1},
}

// ceraShopRowCells 是一行里第 index 个 cell 的数值;那个位置是文字 cell 时返回 false
// (商品号/物品/价格/数量必须在数字位置上,拿文字顶替就是没读对,不能猜)。
func ceraShopRowCells(row []pvf.Token, index int) (int64, bool) {
	if index < 0 || index >= len(row) || row[index].Type != 0 {
		return 0, false
	}
	return int64(row[index].Value), true
}

// resolveCeraShopItemKind 给商城商品的物品补上它自己的种类与堆叠上限:先查
// `list/stackable.lst`(可堆叠,[stackable type]/[stack limit]),再查 `list/equipment.lst`
// (装备/时装,[equipment type])。商城物品不在掉落/任务目录里,落位判定只能看这里。
//
// 为什么必须有这一步:没有 Kind/Stackable,落位一律退化成"装备页 9-64",
// 于是**礼包这类可堆叠物品会被放进装备页** —— 2026-09-16 实测用户报"购买的东西不到背包"
// 就是这个(目录重新生成时把这两个字段丢了,礼包落到 slot 13)。读不到就留空,不猜。
func resolveCeraShopItemKind(a *pvf.Archive, p *CeraShopProduct, stackables, equipment map[uint32]string) {
	path, ok := stackables[p.ItemID]
	p.Stackable = ok
	if !ok {
		path, ok = equipment[p.ItemID]
		if !ok {
			return
		}
	}
	p.Script = path
	script, e := ResolveScript(a, path)
	if e != nil {
		return
	}
	tag := "[equipment type]"
	if p.Stackable {
		tag = "[stackable type]"
	}
	if rows := section(script.Cells, tag); len(rows) > 0 {
		if rows[0].Type == 6 {
			p.Kind = rows[0].Text
		} else {
			p.Kind = fmt.Sprintf("t%d:%d", rows[0].Type, rows[0].Value)
		}
	}
	if p.Stackable {
		if rows := section(script.Cells, "[stack limit]"); len(rows) > 0 && rows[0].Type == 0 && rows[0].Value > 0 {
			p.StackLimit = uint32(rows[0].Value)
		}
	}
	if rows := section(script.Cells, "[expiration date]"); len(rows) > 0 && rows[0].Type == 6 {
		p.Expires = rows[0].Text
	}
}

// ImportCeraShop 从当前 PVF 读出商城目录。只认识上表里的区段与行宽;促销、活动、
// 元数据类区段(折扣/限购/按钮控制…)读不懂的记 Pending。
func ImportCeraShop(a *pvf.Archive) (CeraShop, error) {
	out := CeraShop{Source: a.Snapshot(), Products: map[uint32]CeraShopProduct{}}
	stackableRows, e := a.Tokens("list/stackable.lst")
	if e != nil {
		return out, fmt.Errorf("cera shop needs the stackable index: %w", e)
	}
	stackables, e := IndexedPaths(stackableRows)
	if e != nil {
		return out, fmt.Errorf("cera shop stackable index: %w", e)
	}
	equipmentRows, e := a.Tokens("list/equipment.lst")
	if e != nil {
		return out, fmt.Errorf("cera shop needs the equipment index: %w", e)
	}
	equipment, e := IndexedPaths(equipmentRows)
	if e != nil {
		return out, fmt.Errorf("cera shop equipment index: %w", e)
	}
	var cells []pvf.Token
	for _, path := range []string{"etc/(r)cerashop.etc", "etc/cerashop.etc"} {
		script, e := ReadScript(a, path)
		if e != nil {
			out.Pending = append(out.Pending, path+": "+e.Error())
			continue
		}
		cells = script.Cells
		break
	}
	if cells == nil {
		return out, fmt.Errorf("no cera shop catalog file in this PVF")
	}
	section := ""
	var rows []pvf.Token
	flush := func() {
		if section == "" || len(rows) == 0 {
			rows = nil
			return
		}
		spec, known := ceraShopSections[section]
		if !known {
			out.Pending = append(out.Pending, fmt.Sprintf("%s: %d tokens (no grammar)", section, len(rows)))
			rows = nil
			return
		}
		width, priceAt, countAt := spec[0], spec[1], spec[2]
		if len(rows)%width != 0 {
			out.Pending = append(out.Pending, fmt.Sprintf("%s: %d tokens is not a multiple of %d", section, len(rows), width))
			rows = nil
			return
		}
		for i := 0; i+width <= len(rows); i += width {
			row := rows[i : i+width]
			commodity, cok := ceraShopRowCells(row, 0)
			item, iok := ceraShopRowCells(row, 1)
			if !cok || !iok || commodity <= 0 || item <= 0 {
				continue
			}
			price, pok := ceraShopRowCells(row, priceAt)
			// 金币价的位置随家族不同:9 token 家族是 `商品号 物品 数量 金币价 …`(下标 3),
			// 11 token 家族是 `商品号 物品 金币价 …`(下标 2)。
			goldAt := 2
			if countAt >= 0 {
				goldAt = 3
			}
			gold, gok := ceraShopRowCells(row, goldAt)
			if !pok {
				out.Pending = append(out.Pending, fmt.Sprintf("%s: commodity %d has a non-numeric Cera price cell", section, commodity))
				continue
			}
			if price < 0 {
				// Cera 价为负表示"价格与时长要按买到的那件物品自己的 [avatar type select] 决定",
				// 这里如实现状记 Pending,不猜一个价。
				out.Pending = append(out.Pending, fmt.Sprintf("%s: commodity %d has a negative Cera price", section, commodity))
				continue
			}
			count := int64(1)
			if countAt >= 0 {
				// 数量列是负数(例如 [visual] 的 -1)表示"时长/数量按物品自身决定",按 1 件放行。
				if v, ok := ceraShopRowCells(row, countAt); ok && v > 0 {
					count = v
				}
			}
			if !gok || gold < 0 {
				gold = 0
			}
			if _, seen := out.Products[uint32(commodity)]; !seen {
				row := CeraShopProduct{
					CommodityID: uint32(commodity), ItemID: uint32(item), Count: uint32(count),
					GoldPrice: uint32(gold), CeraPrice: uint32(price), Section: section,
				}
				resolveCeraShopItemKind(a, &row, stackables, equipment)
				out.Products[uint32(commodity)] = row
			}
		}
		rows = nil
	}
	for _, cell := range cells {
		switch cell.Type {
		case 3:
			flush()
			tag := cell.Text
			if strings.HasPrefix(tag, "[/") {
				section = ""
			} else {
				section = tag
			}
		case 0, 6:
			// 文字 cell(类型 6)同样占一行里的一位:行宽按 token 数算。
			rows = append(rows, cell)
		}
	}
	flush()
	if len(out.Products) == 0 {
		return out, fmt.Errorf("the cera shop file has no product row this parser understands")
	}
	return out, nil
}

func LoadCeraShop(path, source string) (CeraShop, error) {
	var s CeraShop
	raw, e := os.ReadFile(path)
	if e != nil {
		return s, e
	}
	if e = json.Unmarshal(raw, &s); e != nil {
		return s, fmt.Errorf("cera shop catalog: %w", e)
	}
	if s.Source.Checksum != source || len(s.Products) == 0 {
		return s, fmt.Errorf("cera shop catalog is not from the current PVF")
	}
	return s, nil
}

// Product 按商品号取商品;取不到就是取不到,不用默认值兜底。
func (s CeraShop) Product(commodityID uint32) (CeraShopProduct, bool) {
	p, ok := s.Products[commodityID]
	return p, ok
}

// SortedCommodities 只用于工具输出与测试断言,保证顺序稳定。
func (s CeraShop) SortedCommodities() []uint32 {
	ids := make([]uint32, 0, len(s.Products))
	for id := range s.Products {
		ids = append(ids, id)
	}
	sort.Slice(ids, func(i, j int) bool { return ids[i] < ids[j] })
	return ids
}

// ItemIndex 按**物品模板号**索引商城商品,给"不在掉落/任务/商店目录里的商城物品"用。
//
// 为什么必须有这个:商城商品的固有属性(尤其 `Kind`)只由**它自己的 PVF 脚本**给出
// (`resolveCeraShopItemKind` 读 `[stackable type]` / `[equipment type]`),而商城货
// (时装、礼券、宠物…)不在 gameplay.json(只收录怪物掉落/任务奖励)里,也一般不在
// NPC 商店目录里。城镇里拖动/穿脱要按"这件东西是什么种类"决定归属,查不到就会把
// 请求拒掉 —— 2026-09-17 实测:买来的武器装扮 412600241 因此在装备时被拒
// (`item_move_rejected: space 1/3 move source is not an avatar (kind "")`)。
//
// 同一模板可能挂在多个商品号下(例:628002 与 628003 分别对应物品 412600242/412600241,
// 也有同一物品挂多个价位的),它们的固有属性来自同一份 PVF 脚本、必须一致;这里按
// **商品号升序**取第一条作为代表,保证结果稳定可复现(不依赖 map 迭代顺序)。
func (s CeraShop) ItemIndex() map[uint32]CeraShopProduct {
	out := make(map[uint32]CeraShopProduct, len(s.Products))
	for _, id := range s.SortedCommodities() {
		p := s.Products[id]
		if _, seen := out[p.ItemID]; seen {
			continue
		}
		out[p.ItemID] = p
	}
	return out
}
