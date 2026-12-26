package catalog

import "fmt"

// SaleValue 返回一件物品按当前 PVF 定义卖给 NPC 时的单价。
//
// 取证(全部来自本机 data/Script.inner.pvf,不是外部常数):当前 PVF 的每个装备
// 脚本都各自写了三个互相独立的金额字段,例如
//
//	equipment/character/common/shoes/leather/100261068.equ
//	    [price] 300   [repair price] 240   [value] 216
//	equipment/character/swordman/weapon/beamsword/chn_401040098.equ
//	    [price] 12000 [repair price] 9600  [value] 8640
//
// 本项目在 etc/disjoint.etc 的分解公式里(internal/catalog/disjoint.go)已经把
// [value](缺失时退回 [price])当作"这件装备的价值"来读,这里沿用同一个来源,
// 不另外发明任何比例常数。
//
// 待校准:客户端 MultiSellItemWindow::onClickSellBtn(0x146ba1540 @0x146ba16ce)
// 自己用物品脚本对象的虚表槽 +0x190 算出确认框里显示的总价。本版本还没有把那
// 个虚表槽解析到具体字段,所以服务端成交价与确认框显示价是否完全一致要等实测;
// CMD22 成功事件里同时记录 [value] 与 [price],实测后照着改即可。
func (g Gameplay) SaleValue(template uint32) (uint32, error) {
	value, _, e := g.ItemPrices(template)
	return value, e
}

// ItemPrices 同时返回 [value] 与 [price],用于成交与取证记录。
func (g Gameplay) ItemPrices(template uint32) (uint32, uint32, error) {
	item, ok := g.Items[template]
	if !ok {
		return 0, 0, fmt.Errorf("item %d is absent from the current PVF catalog", template)
	}
	read := func(tag string) (uint32, bool) {
		rows := section(item.Source.Cells, tag)
		if len(rows) != 1 || rows[0].Type != 0 || rows[0].Value < 0 {
			return 0, false
		}
		return uint32(rows[0].Value), true
	}
	price, hasPrice := read("[price]")
	value, hasValue := read("[value]")
	if !hasValue {
		if !hasPrice {
			return 0, 0, fmt.Errorf("item %d has no source sale value", template)
		}
		value = price
	}
	return value, price, nil
}
