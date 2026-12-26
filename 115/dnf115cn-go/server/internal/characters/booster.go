package characters

import (
	"context"
	"fmt"
)

// BoosterReward 是一次开箱开出的物品:落位所需的全部信息由调用方从当前 PVF 的
// 商店/物品目录取(种类、堆叠上限、该放哪一页、耐久)。
type BoosterReward struct {
	Avatar     bool
	Template   uint32
	Count      uint32
	Stackable  bool
	StackLimit uint32
	Durability uint16
	SlotMin    uint16
	SlotMax    uint16
}

// BoosterGranted 是一次开箱真正发到手的一条:模板号、**这次开出**的数量、落在哪一格。
// Count 是这一条发出去的数量,不是落位后那一摞的总数——背包里已经有同种物品时,
// 落位后的总数会更大(实测:10002617 原本 1 个,再开出 1 个后那一摞变成 2),
// 而客户端的结果窗与应答要显示的是**这次开出多少**。
type BoosterGranted struct {
	Template uint32
	Count    uint32
	Slot     uint16
}

// BoosterUse 是一次"使用开箱道具"的完整请求。
type BoosterUse struct {
	Count         uint32 // number of boxes; zero retains the legacy one-box caller
	Role          int64
	Origin        string
	Slot          uint16 // 开箱道具所在格
	Template      uint32 // 开箱道具模板号
	Material      uint32 // [need material] 的材料模板号,0 表示不额外消耗
	MaterialCount uint32
	Rewards       []BoosterReward
}

// UseBooster 在一个事务里完成开箱:扣掉一个开箱道具、按 [need material] 扣材料、
// 把开出的物品写进存档。奖励由调用方按 PVF 的权重表抽好传入,本函数不认识具体物品,
// 也不在这里掷骰子——掷骰放在调用方,便于离线重放时固定种子复核。
func (s *Store) UseBooster(ctx context.Context, u BoosterUse) (Item, []BoosterGranted, error) {
	usedItem := Item{Slot: u.Slot, Template: u.Template}
	var granted []BoosterGranted
	if u.Template == 0 {
		return usedItem, nil, fmt.Errorf("booster template is required")
	}
	if u.Count == 0 {
		u.Count = 1
	}
	if u.Count > 100 || len(u.Rewards) == 0 || u.Material == u.Template {
		return usedItem, nil, fmt.Errorf("invalid booster transaction")
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return usedItem, nil, e
	}
	defer tx.Rollback()
	if e = tx.QueryRowContext(ctx, "SELECT quantity FROM stackable_items WHERE character_id=? AND slot=? AND template=?",
		u.Role, u.Slot, u.Template).Scan(&usedItem.Quantity); e != nil {
		return usedItem, nil, e
	}
	if usedItem.Quantity < u.Count {
		return usedItem, nil, fmt.Errorf("empty booster stack")
	}
	if u.Material != 0 {
		if u.MaterialCount == 0 {
			return usedItem, nil, fmt.Errorf("material count is required")
		}
		rows, e := tx.QueryContext(ctx, "SELECT slot, quantity FROM stackable_items WHERE character_id=? AND template=? ORDER BY quantity DESC", u.Role, u.Material)
		if e != nil {
			return usedItem, nil, e
		}
		type stack struct {
			slot     uint16
			quantity uint32
		}
		var stacks []stack
		var total uint64
		for rows.Next() {
			var st stack
			if e = rows.Scan(&st.slot, &st.quantity); e != nil {
				rows.Close()
				return usedItem, nil, e
			}
			stacks = append(stacks, st)
			total += uint64(st.quantity)
		}
		e = rows.Err()
		rows.Close()
		if e != nil {
			return usedItem, nil, e
		}
		if total < uint64(u.MaterialCount) {
			return usedItem, nil, &MissingMaterialError{Template: u.Material, Have: total, Need: uint64(u.MaterialCount)}
		}
		remaining := u.MaterialCount
		for _, st := range stacks {
			if remaining == 0 {
				break
			}
			take := st.quantity
			if take > remaining {
				take = remaining
			}
			remaining -= take
			if take == st.quantity {
				if _, e = tx.ExecContext(ctx, "DELETE FROM stackable_items WHERE character_id=? AND slot=?", u.Role, st.slot); e != nil {
					return usedItem, nil, e
				}
				continue
			}
			if _, e = tx.ExecContext(ctx, "UPDATE stackable_items SET quantity=quantity-? WHERE character_id=? AND slot=?", take, u.Role, st.slot); e != nil {
				return usedItem, nil, e
			}
		}
	}
	usedItem.Quantity -= u.Count
	if usedItem.Quantity == 0 {
		if _, e = tx.ExecContext(ctx, "DELETE FROM stackable_items WHERE character_id=? AND slot=? AND template=?", u.Role, u.Slot, u.Template); e != nil {
			return usedItem, nil, e
		}
	} else if _, e = tx.ExecContext(ctx, "UPDATE stackable_items SET quantity=? WHERE character_id=? AND slot=? AND template=?",
		usedItem.Quantity, u.Role, u.Slot, u.Template); e != nil {
		return usedItem, nil, e
	}
	if len(u.Rewards) > 0 {
		used, e := usedBagSlots(ctx, tx, u.Role)
		if e != nil {
			return usedItem, nil, e
		}
		for index, r := range u.Rewards {
			if r.Template == 0 || r.Count == 0 {
				return usedItem, nil, fmt.Errorf("booster reward is incomplete")
			}
			var row Item
			if r.Stackable {
				if r.SlotMin == 0 || r.SlotMax < r.SlotMin {
					return usedItem, nil, fmt.Errorf("booster reward %d has no sourced bag page", r.Template)
				}
				row, e = placeStackable(ctx, tx, u.Role, r.Template, r.Count, r.StackLimit, r.SlotMin, r.SlotMax, used)
			} else if r.Avatar {
				if r.Count != 1 {
					return usedItem, nil, fmt.Errorf("avatar reward must be individual")
				}
				row, e = placeAvatar(ctx, tx, u.Role, r.Template, fmt.Sprintf("%s:%d", u.Origin, index))
				if e == nil {
					_, e = tx.ExecContext(ctx, "UPDATE items SET durability=? WHERE id=?", r.Durability, row.ID)
					row.Durability = r.Durability
				}
			} else {
				if r.Count != 1 {
					return usedItem, nil, fmt.Errorf("equipment reward must be one per instance")
				}
				row, e = placeEquipment(ctx, tx, u.Role, r.Template, r.Durability, fmt.Sprintf("%s:%d", u.Origin, index), used)
			}
			if e != nil {
				return usedItem, nil, e
			}
			granted = append(granted, BoosterGranted{Template: r.Template, Count: r.Count, Slot: row.Slot})
		}
	}
	return usedItem, granted, tx.Commit()
}
