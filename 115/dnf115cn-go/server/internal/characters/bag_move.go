package characters

import (
	"context"
	"database/sql"
	"dnflocal/internal/catalog"
	"encoding/binary"
	"fmt"
)

type BagMoveResult struct {
	Rows    [2]Item
	Present [2]bool
	Amount  uint32
}

// These ranges are the current CN item-space representation already used
// by its inventory bootstrap. PVF decides each item's type and stack limit.
//
// 3-8 是快捷栏格位:客户端会把材料拖进去(2026-09-16 实测,请求把空快捷格放在
// 前面、材料放在后面),所以这一段不按分页限制种类,只要求是可堆叠物品。
func compatibleBagSlot(def catalog.Item, slot uint16) bool {
	if !def.Stackable {
		_, ok := BodySlots[def.Kind]
		return ok && slot >= 9 && slot <= 64
	}
	if slot >= 3 && slot <= 8 {
		return true
	}
	min, max, ok := StackableSlotRange(def.Kind)
	return ok && slot >= min && slot <= max
}

// StackableSlotRange 是 catalog 那一份分页规则的别名:导入期(直掉物能不能入库)
// 与运行期(奖励/拾取落哪一格)必须读同一份规则,这里只保留字符包内的调用点不
// 漂移。规则本身与依据见 catalog.StackableSlotRange。
func StackableSlotRange(kind string) (uint16, uint16, bool) {
	return catalog.StackableSlotRange(kind)
}
func bagItem(ctx context.Context, tx *sql.Tx, role int64, slot uint16) (Item, bool, error) {
	i := Item{Slot: slot}
	e := tx.QueryRowContext(ctx, "SELECT id,template,durability FROM items WHERE character_id=? AND space=0 AND slot=?", role, slot).Scan(&i.ID, &i.Template, &i.Durability)
	if e == nil {
		return i, true, nil
	}
	if e != sql.ErrNoRows {
		return i, false, e
	}
	e = tx.QueryRowContext(ctx, "SELECT template,quantity FROM stackable_items WHERE character_id=? AND slot=?", role, slot).Scan(&i.Template, &i.Quantity)
	if e == sql.ErrNoRows {
		return i, false, nil
	}
	return i, e == nil, e
}
func relocateReceipts(ctx context.Context, tx *sql.Tx, role int64, src, dst uint16, sourceID, destinationID uint32) error {
	for _, table := range []string{"tutorial_rewards", "stackable_pickups"} {
		var exists int
		if e := tx.QueryRowContext(ctx, "SELECT count(*) FROM sqlite_master WHERE type='table' AND name=?", table).Scan(&exists); e != nil {
			return e
		}
		if exists == 0 {
			continue
		}
		_, e := tx.ExecContext(ctx, "UPDATE "+table+" SET slot=CASE WHEN slot=? AND template=? THEN ? WHEN slot=? AND template=? THEN ? ELSE slot END WHERE character_id=?", src, sourceID, dst, dst, destinationID, src, role)
		if e != nil {
			return e
		}
	}
	return nil
}

// BagMove 是 CMD19(ENUM_CMDPACKET_MOVE_ITEMSPACE)的请求正文。
//
// 布局(教学会话里对装备拖动/背包整理的既有解析,2026-09-16 起城镇拖动共用):
//
//	b[0]      from 空间
//	b[1..3]   from 格号
//	b[3..7]   from 物品模板号(空位为 0)
//	b[7..11]  数量(0 = 整叠)
//	b[11]     to 空间
//	b[12..14] to 格号
//	b[14..18] to 物品模板号(空位为 0)
//	b[18..22] 必须为 0
//	b[22..26] 必须为 0xffffffff
//	b[26..32] 必须为 0
type BagMove struct {
	FromSpace, ToSpace byte
	FromSlot, ToSlot   uint16
	FromID, ToID       uint32
	Amount             uint32
}

func DecodeBagMove(b []byte) (BagMove, error) {
	var m BagMove
	if len(b) != 32 {
		return m, fmt.Errorf("unsupported item move envelope of %d bytes", len(b))
	}
	if binary.LittleEndian.Uint32(b[18:]) != 0 || binary.LittleEndian.Uint32(b[22:]) != ^uint32(0) {
		return m, fmt.Errorf("unsupported item move option")
	}
	for _, v := range b[26:] {
		if v != 0 {
			return m, fmt.Errorf("unknown item move alignment")
		}
	}
	m.FromSpace, m.ToSpace = b[0], b[11]
	m.FromSlot, m.ToSlot = binary.LittleEndian.Uint16(b[1:]), binary.LittleEndian.Uint16(b[12:])
	m.FromID, m.ToID = binary.LittleEndian.Uint32(b[3:]), binary.LittleEndian.Uint32(b[14:])
	m.Amount = binary.LittleEndian.Uint32(b[7:])
	return m, nil
}

// MoveBagSlots validates both captured identities and commits both endpoints
// together. Item instances and acquisition receipts are never recreated.
func (s *Store) MoveBagSlots(ctx context.Context, role int64, first, second uint16, firstID, secondID, amount uint32, g catalog.Gameplay) (BagMoveResult, error) {
	return s.MoveBagSlotsWith(ctx, role, first, second, firstID, secondID, amount, func(template uint32) (catalog.Item, bool) {
		v, ok := g.Items[template]
		return v, ok
	})
}

// MoveBagSlotsWith 与 MoveBagSlots 相同,但物品定义由调用方给:城镇里的拖动要能
// 处理不在游戏目录(只收录掉落/任务物品)里的商品——最典型的是商店买来的可堆叠
// 材料,它们的种类/堆叠上限来自商店目录对同一份 PVF 的解析。
func (s *Store) MoveBagSlotsWith(ctx context.Context, role int64, first, second uint16, firstID, secondID, amount uint32, lookup func(uint32) (catalog.Item, bool)) (BagMoveResult, error) {
	var out BagMoveResult
	if first == second {
		return out, fmt.Errorf("identical bag slots")
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return out, e
	}
	defer tx.Rollback()
	a, ap, e := bagItem(ctx, tx, role, first)
	if e != nil {
		return out, e
	}
	b, bp, e := bagItem(ctx, tx, role, second)
	if e != nil {
		return out, e
	}
	if a.Template != firstID || b.Template != secondID {
		return out, fmt.Errorf("stale inventory move identities")
	}
	if !ap && !bp {
		return out, fmt.Errorf("both slots empty")
	}
	if !ap {
		a, b, ap, bp = b, a, bp, ap
	}
	def, ok := lookup(a.Template)
	// A stackable already sitting in a wrong page (for example an old direct
	// GM grant) must still be able to move out to a valid page; the destination
	// checks and the occupied-slot checks below remain authoritative.
	if !ok || !compatibleBagSlot(def, b.Slot) || (!def.Stackable && !compatibleBagSlot(def, a.Slot)) {
		return out, fmt.Errorf("source item is not allowed in this bag slot")
	}
	if bp {
		other, ok := lookup(b.Template)
		if !ok || !compatibleBagSlot(other, a.Slot) || !compatibleBagSlot(other, b.Slot) || other.Stackable != def.Stackable {
			return out, fmt.Errorf("destination item is not allowed in source slot")
		}
	}
	if !def.Stackable {
		if amount > 1 {
			return out, fmt.Errorf("equipment is not a stack")
		}
		if _, e = tx.ExecContext(ctx, "UPDATE items SET slot=-1 WHERE id=?", a.ID); e != nil {
			return out, e
		}
		if bp {
			if _, e = tx.ExecContext(ctx, "UPDATE items SET slot=? WHERE id=?", a.Slot, b.ID); e != nil {
				return out, e
			}
		}
		if _, e = tx.ExecContext(ctx, "UPDATE items SET slot=? WHERE id=?", b.Slot, a.ID); e != nil {
			return out, e
		}
		out.Amount = 1
	} else {
		// StackLimit == 0 表示来源 PVF 缺省/零 [stack limit]；旧端 1.1.0
		// sub_14143BEA0 置 hasLimit=0，运行期回退全局配置 +0x53C=1,000,000。
		limit := catalog.EffectiveStackLimit(def.StackLimit)
		if a.Quantity == 0 || a.Quantity > limit {
			return out, fmt.Errorf("source stack violates PVF limit")
		}
		moved := amount
		if moved == 0 {
			moved = a.Quantity
		}
		if moved > a.Quantity {
			return out, fmt.Errorf("insufficient source quantity")
		}
		if bp && b.Template != a.Template {
			other, ok := lookup(b.Template)
			if !ok {
				return out, fmt.Errorf("destination item is absent from the catalog")
			}
			otherLimit := catalog.EffectiveStackLimit(other.StackLimit)
			if b.Quantity == 0 || b.Quantity > otherLimit {
				return out, fmt.Errorf("destination stack violates PVF limit")
			}
			if moved != a.Quantity {
				return out, fmt.Errorf("partial swap of different stacks unsupported")
			}
			if _, e = tx.ExecContext(ctx, "UPDATE stackable_items SET slot=-1 WHERE character_id=? AND slot=?", role, a.Slot); e != nil {
				return out, e
			}
			if _, e = tx.ExecContext(ctx, "UPDATE stackable_items SET slot=? WHERE character_id=? AND slot=?", a.Slot, role, b.Slot); e != nil {
				return out, e
			}
			if _, e = tx.ExecContext(ctx, "UPDATE stackable_items SET slot=? WHERE character_id=? AND slot=-1", b.Slot, role); e != nil {
				return out, e
			}
			if e = relocateReceipts(ctx, tx, role, a.Slot, b.Slot, a.Template, b.Template); e != nil {
				return out, e
			}
			out.Amount = 0 //native full-stack exchange
		} else {
			if b.Quantity > limit {
				return out, fmt.Errorf("destination quantity exceeds PVF limit")
			}
			room := limit - b.Quantity
			if moved > room {
				moved = room
			}
			if moved == 0 {
				return out, fmt.Errorf("destination stack full")
			}
			remaining := a.Quantity - moved
			if remaining == 0 {
				_, e = tx.ExecContext(ctx, "DELETE FROM stackable_items WHERE character_id=? AND slot=?", role, a.Slot)
			} else {
				_, e = tx.ExecContext(ctx, "UPDATE stackable_items SET quantity=? WHERE character_id=? AND slot=?", remaining, role, a.Slot)
			}
			if e != nil {
				return out, e
			}
			if _, e = tx.ExecContext(ctx, "INSERT INTO stackable_items VALUES(?,?,?,?) ON CONFLICT(character_id,slot) DO UPDATE SET quantity=excluded.quantity", role, b.Slot, a.Template, b.Quantity+moved); e != nil {
				return out, e
			}
			if remaining == 0 {
				if e = relocateReceipts(ctx, tx, role, a.Slot, b.Slot, a.Template, 0); e != nil {
					return out, e
				}
			}
			out.Amount = moved
		}
	}
	for j, slot := range []uint16{first, second} {
		out.Rows[j], out.Present[j], e = bagItem(ctx, tx, role, slot)
		if e != nil {
			return out, e
		}
	}
	return out, tx.Commit()
}
