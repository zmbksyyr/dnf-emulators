package characters

import (
	"context"
	"dnflocal/internal/catalog"
	"encoding/binary"
	"fmt"
)

// BuyRequest 是当前客户端 CMD21 (ENUM_CMDPACKET_BUY_ITEM) 的请求。
//
// 取证(本机隔离客户端 DNF.exe 55.9.19.0):
//   - 发送器 ItemBuyConfirmWindow::sendBuyItemPacket 0x146b911b0,
//     0x146b91474 起依次写 u32 itemIndex、u32 data、u32 shopIndex、u32 npcIndex、
//     u8 packetType、u32 slotId;同一函数里的日志串
//     "itemIndex = %d, data = %d, shopIndex = %d, npcIndex = %d, packetType = %d, slotId = %d"
//     给出了这六个字段的名字与顺序;
//   - 0x146b91563 处 `lea eax,[rcx-7]; test eax,0xfffffffc` 说明 packetType
//     7/8/9/10 才走这条发送路径,其中 8 另走一支;
//   - 2026-09-16 实测明文 24 字节(21 有效 + 3 填充):
//     59 0c 00 00 | 01 00 00 00 | 02 00 00 00 | 01 00 00 00 | 07 | 01 00 00 00
//     即 itemIndex=3161、data=1、shopIndex=2、npcIndex=1、packetType=7、slotId=1,
//     与 `ItemShop/EquipmentShop1.shp`([NPC] 1,[item] 1 [index] 3161)完全对应。
type BuyRequest struct {
	Template   uint32
	Quantity   uint32
	Shop       uint32
	NPC        uint32
	PacketType byte
	Slot       uint32
}

const currentBuyRequestSize = 21

func DecodeBuyRequest(b []byte) (BuyRequest, error) {
	var r BuyRequest
	if len(b) < currentBuyRequestSize || len(b) > currentBuyRequestSize+8 {
		return r, fmt.Errorf("unsupported buy envelope of %d bytes", len(b))
	}
	for _, v := range b[currentBuyRequestSize:] {
		if v != 0 {
			return r, fmt.Errorf("unknown buy envelope padding")
		}
	}
	r.Template = binary.LittleEndian.Uint32(b)
	r.Quantity = binary.LittleEndian.Uint32(b[4:])
	r.Shop = binary.LittleEndian.Uint32(b[8:])
	r.NPC = binary.LittleEndian.Uint32(b[12:])
	r.PacketType = b[16]
	r.Slot = binary.LittleEndian.Uint32(b[17:])
	// `data` 这一格实测不是恒为数量:装备购买发 0(装备按件成交),可堆叠商品发真实
	// 数量。这里只挡明显越界的值,0 留给调用方按"单件"处理(装备固定数量 1)。
	if r.Quantity > 10000 {
		return r, fmt.Errorf("unsupported buy quantity %d", r.Quantity)
	}
	// 本版本只实测过 packetType 7;客户端 0x146b91563 把 7/9/10 走成同一条发送
	// 路径(8 另走一支),所以同样受理,其余一律拒绝而不是猜。
	if r.PacketType != 7 && r.PacketType != 9 && r.PacketType != 10 {
		return r, fmt.Errorf("unverified buy packet type %d", r.PacketType)
	}
	return r, nil
}

// PurchasedItem 是一次成交后真正入库的那一格。
type PurchasedItem struct {
	Item      Item
	Stackable bool
	Spent     uint64
}

// BuyItem 扣金币并把商品写进存档。单价、耐久、堆叠上限与可堆叠物品该占的格位段
// (slotMin..slotMax)全部由调用方从当前 PVF 商店目录与物品种类取,本函数不认识
// 任何具体物品。装备固定进 9-64。
func (s *Store) BuyItem(ctx context.Context, role int64, origin string, r BuyRequest, unitPrice uint32, durability uint16, stackable bool, stackLimit uint32, slotMin, slotMax uint16, materials ...catalog.QuestMaterial) (PurchasedItem, uint32, error) {
	var out PurchasedItem
	if r.Quantity == 0 || r.Quantity > 10000 {
		return out, 0, fmt.Errorf("invalid purchase quantity")
	}
	if unitPrice == 0 && len(materials) == 0 {
		return out, 0, fmt.Errorf("shop item %d has no source gold price", r.Template)
	}
	if stackable {
		if slotMin == 0 || slotMax < slotMin {
			return out, 0, fmt.Errorf("shop item %d has no sourced bag page", r.Template)
		}
	} else {
		slotMin, slotMax = 9, 64
	}
	if !stackable && r.Quantity != 1 {
		return out, 0, fmt.Errorf("equipment purchases carry one unit, not %d", r.Quantity)
	}
	spent := uint64(unitPrice) * uint64(r.Quantity)
	if spent > uint64(^uint32(0)) {
		return out, 0, fmt.Errorf("purchase total overflows")
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return out, 0, e
	}
	defer tx.Rollback()
	seen := map[uint32]bool{}
	for _, cost := range materials {
		if cost.Template == 0 || cost.Amount == 0 || seen[cost.Template] {
			return out, 0, fmt.Errorf("invalid material cost")
		}
		seen[cost.Template] = true
		need := uint64(cost.Amount) * uint64(r.Quantity)
		if need > uint64(^uint32(0)) {
			return out, 0, fmt.Errorf("material cost overflow")
		}
		rows, e := tx.QueryContext(ctx, "SELECT slot,quantity FROM stackable_items WHERE character_id=? AND template=? ORDER BY slot", role, cost.Template)
		if e != nil {
			return out, 0, e
		}
		type stack struct {
			slot     uint16
			quantity uint32
		}
		var stacks []stack
		var have uint64
		for rows.Next() {
			var v stack
			if e = rows.Scan(&v.slot, &v.quantity); e != nil {
				rows.Close()
				return out, 0, e
			}
			stacks = append(stacks, v)
			have += uint64(v.quantity)
		}
		e = rows.Err()
		rows.Close()
		if e != nil {
			return out, 0, e
		}
		if have < need {
			return out, 0, &MissingMaterialError{Template: cost.Template, Have: have, Need: need}
		}
		left := need
		for _, st := range stacks {
			if left == 0 {
				break
			}
			take := uint64(st.quantity)
			if take > left {
				take = left
			}
			left -= take
			if take == uint64(st.quantity) {
				_, e = tx.ExecContext(ctx, "DELETE FROM stackable_items WHERE character_id=? AND slot=?", role, st.slot)
			} else {
				_, e = tx.ExecContext(ctx, "UPDATE stackable_items SET quantity=quantity-? WHERE character_id=? AND slot=?", take, role, st.slot)
			}
			if e != nil {
				return out, 0, e
			}
		}
	}
	if _, e = tx.ExecContext(ctx, "INSERT OR IGNORE INTO wallets(character_id,gold) VALUES(?,0)", role); e != nil {
		return out, 0, e
	}
	res, e := tx.ExecContext(ctx, "UPDATE wallets SET gold=gold-? WHERE character_id=? AND gold>=?", spent, role, spent)
	if e != nil {
		return out, 0, e
	}
	changed, e := res.RowsAffected()
	if e != nil {
		return out, 0, e
	}
	if changed != 1 {
		return out, 0, fmt.Errorf("insufficient gold")
	}
	used, e := usedBagSlots(ctx, tx, role)
	if e != nil {
		return out, 0, e
	}
	if stackable {
		row, e := placeStackable(ctx, tx, role, r.Template, r.Quantity, stackLimit, slotMin, slotMax, used)
		if e != nil {
			return out, 0, e
		}
		out = PurchasedItem{Item: row, Stackable: true, Spent: spent}
	} else {
		row, e := placeEquipment(ctx, tx, role, r.Template, durability, origin, used)
		if e != nil {
			return out, 0, e
		}
		out = PurchasedItem{Item: row, Spent: spent}
	}
	var balance uint64
	if e = tx.QueryRowContext(ctx, "SELECT gold FROM wallets WHERE character_id=?", role).Scan(&balance); e != nil {
		return out, 0, e
	}
	return out, uint32(balance), tx.Commit()
}
