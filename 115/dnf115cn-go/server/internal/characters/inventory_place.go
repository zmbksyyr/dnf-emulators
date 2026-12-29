package characters

import (
	"context"
	"database/sql"
	"dnflocal/internal/catalog"
	"fmt"
)

// usedBagSlots 收集该角色主背包(空间 0)与可堆叠表里已占用的格号,供落位时选空。
func usedBagSlots(ctx context.Context, tx *sql.Tx, role int64) (map[uint32]bool, error) {
	used := map[uint32]bool{}
	rows, e := tx.QueryContext(ctx, "SELECT slot FROM items WHERE character_id=? AND space=0", role)
	if e != nil {
		return nil, e
	}
	for rows.Next() {
		var n uint32
		if e = rows.Scan(&n); e != nil {
			rows.Close()
			return nil, e
		}
		used[n] = true
	}
	e = rows.Err()
	rows.Close()
	if e != nil {
		return nil, e
	}
	stacks, e := tx.QueryContext(ctx, "SELECT slot FROM stackable_items WHERE character_id=?", role)
	if e != nil {
		return nil, e
	}
	for stacks.Next() {
		var n uint32
		if e = stacks.Scan(&n); e != nil {
			stacks.Close()
			return nil, e
		}
		used[n] = true
	}
	e = stacks.Err()
	stacks.Close()
	return used, e
}

// placeStackable 把 quantity 个 template 放进 [slotMin,slotMax] 这一页:优先并入同
// 模板且未超上限的堆叠,否则取该页第一个空格。stackLimit == 0 表示来源 PVF
// 缺省/零 [stack limit],按旧端 1.1.0 运行期默认值 catalog.DefaultStackLimit
// (1,000,000)处理。
func placeStackable(ctx context.Context, tx *sql.Tx, role int64, template, quantity, stackLimit uint32, slotMin, slotMax uint16, used map[uint32]bool) (Item, error) {
	stackLimit = catalog.EffectiveStackLimit(stackLimit)
	var slot, stacked uint32
	merged := false
	e := tx.QueryRowContext(ctx, "SELECT slot,quantity FROM stackable_items WHERE character_id=? AND template=? AND quantity+?<=? ORDER BY slot LIMIT 1",
		role, template, quantity, stackLimit).Scan(&slot, &stacked)
	if e == nil {
		merged = true
	} else if e != sql.ErrNoRows {
		return Item{}, e
	}
	if !merged {
		slot = uint32(slotMin)
		for slot <= uint32(slotMax) && used[slot] {
			slot++
		}
		if slot > uint32(slotMax) {
			return Item{}, fmt.Errorf("consumable bag full")
		}
		stacked = 0
	}
	if uint64(quantity)+uint64(stacked) > uint64(^uint32(0)) {
		return Item{}, fmt.Errorf("stack quantity overflow")
	}
	quantity += stacked
	if quantity > stackLimit {
		return Item{}, fmt.Errorf("stack quantity overflow")
	}
	if _, e := tx.ExecContext(ctx, "INSERT INTO stackable_items VALUES(?,?,?,?) ON CONFLICT(character_id,slot) DO UPDATE SET template=excluded.template,quantity=excluded.quantity",
		role, slot, template, quantity); e != nil {
		return Item{}, e
	}
	used[slot] = true
	return Item{Slot: uint16(slot), Template: template, Quantity: quantity}, nil
}

// placeEquipment 把一件装备放进主背包 9-64 的第一个空格。
func placeEquipment(ctx context.Context, tx *sql.Tx, role int64, template uint32, durability uint16, origin string, used map[uint32]bool) (Item, error) {
	slot := uint32(9)
	for slot <= 64 && used[slot] {
		slot++
	}
	if slot > 64 {
		return Item{}, fmt.Errorf("equipment bag full")
	}
	res, e := tx.ExecContext(ctx, "INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(?,0,?,?,?,?)",
		role, slot, template, durability, origin)
	if e != nil {
		return Item{}, e
	}
	id, e := res.LastInsertId()
	if e != nil {
		return Item{}, e
	}
	used[slot] = true
	return Item{ID: id, Slot: uint16(slot), Template: template, Durability: durability}, nil
}
