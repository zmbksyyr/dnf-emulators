package inventory

import (
	"dfolauncher/gm/internal/servercompat/catalog"
	"encoding/json"
	"fmt"
)

type AwardReceipt struct {
	Template, Amount uint32
	Slots            []uint16
}
type Awarder struct {
	Catalog   catalog.LootCatalog
	Rules     BagRules
	Equipment *EquipmentCatalog
}

func (a *Awarder) Grant(raw json.RawMessage, id, amount uint32) (json.RawMessage, AwardReceipt, error) {
	r := AwardReceipt{Template: id, Amount: amount}
	if a == nil || a.Catalog.Source.Checksum != a.Rules.Source {
		return nil, r, fmt.Errorf("inventory award source missing")
	}
	b, e := ReadBag(raw)
	if e != nil {
		return nil, r, e
	}
	if id == 0 || a.Catalog.Items[id].Kind == "stackable" {
		var slot uint16
		b, slot, e = b.Add(a.Catalog, a.Rules, id, amount, stackableAwardExpiry(id))
		r.Slots = []uint16{slot}
	} else {
		if a.Equipment == nil || a.Equipment.Source.Checksum != a.Rules.Source {
			return nil, r, fmt.Errorf("equipment award source missing")
		}
		// 类型分流也读取继承字段，避免薄壳装备在进入上游发奖逻辑前被拒绝。
		definition, err := a.Equipment.definitionResolved(id, 0)
		if err != nil {
			return nil, r, err
		}
		kind := definition.Fields["[equipment type]"]
		if len(kind) == 0 {
			return nil, r, fmt.Errorf("物品缺少装备类型")
		}
		space := EquipmentBagSpace(kind[0].Text)
		if space == 1 || space == 7 {
			b, r.Slots, e = b.addSpecialAward(space, id, amount)
		} else {
			b, r.Slots, e = b.AddEquipment(a.Equipment, a.Rules.EquipmentSlots, id, amount)
		}
	}
	if e != nil {
		return nil, r, e
	}
	out, e := SaveBag(raw, b)
	return out, r, e
}

// 专用容器沿用礼盒发放的容量与永久物品记录，避免时装落到普通装备栏。
func (b Bag) addSpecialAward(space byte, id, amount uint32) (Bag, []uint16, error) {
	capacity := uint16(210)
	if space == 7 {
		capacity = 140
	}
	if amount == 0 || amount > uint32(capacity) {
		return b, nil, fmt.Errorf("专用背包发放数量超出容量")
	}
	occupied := map[uint16]bool{}
	for _, item := range b.Special[space] {
		occupied[item.Slot] = true
	}
	var slots []uint16
	for slot := uint16(0); slot < capacity && uint32(len(slots)) < amount; slot++ {
		if !occupied[slot] {
			slots = append(slots, slot)
		}
	}
	if uint32(len(slots)) != amount {
		return b, nil, fmt.Errorf("时装或宠物背包空间不足")
	}
	copySpecial := make(map[byte][]BagEquipment, len(b.Special)+1)
	for key, rows := range b.Special {
		copySpecial[key] = rows
	}
	rows := append([]BagEquipment(nil), b.Special[space]...)
	for _, slot := range slots {
		rows = append(rows, BagEquipment{Slot: slot, Template: id})
	}
	copySpecial[space] = rows
	b.Special = copySpecial
	return b, slots, nil
}
