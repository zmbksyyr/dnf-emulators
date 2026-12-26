package characters

import (
	"context"
	"database/sql"
	"fmt"
)

// Exact55 144f9af30 maps current expansion level 0/1/2 to these PVF IDs.
// NOTI13 14572d838 shifts its u16 header right three bits for the UI level.
var inventoryUpgradeTickets55 = [3]uint32{2660296, 2660297, 2683675}

func (s *Store) OpenInventoryUpgrade(ctx context.Context) error {
	_, e := s.db.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS inventory_expansion_v110(character_id INTEGER PRIMARY KEY,level INTEGER NOT NULL CHECK(level BETWEEN 0 AND 3))`)
	return e
}
func (s *Store) InventoryExpansion(ctx context.Context, role int64) (uint16, error) {
	var level uint16
	e := s.db.QueryRowContext(ctx, `SELECT coalesce((SELECT level FROM inventory_expansion_v110 WHERE character_id=?),0)`, role).Scan(&level)
	return level, e
}
func (s *Store) UpgradeInventory(ctx context.Context, role int64, slot uint16) (Item, uint16, error) {
	out := Item{Slot: slot}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return out, 0, e
	}
	defer tx.Rollback()
	var level uint16
	if e = tx.QueryRowContext(ctx, `SELECT coalesce((SELECT level FROM inventory_expansion_v110 WHERE character_id=?),0)`, role).Scan(&level); e != nil {
		return out, 0, e
	}
	if level >= uint16(len(inventoryUpgradeTickets55)) {
		return out, level, fmt.Errorf("物品栏已达到当前客户端扩展上限")
	}
	if e = tx.QueryRowContext(ctx, `SELECT template,quantity FROM stackable_items WHERE character_id=? AND slot=?`, role, slot).Scan(&out.Template, &out.Quantity); e != nil {
		if e == sql.ErrNoRows {
			return out, level, fmt.Errorf("背包中没有对应扩展券，请先将扩展券放入背包")
		}
		return out, level, e
	}
	if out.Template != inventoryUpgradeTickets55[level] || out.Quantity == 0 {
		return out, level, fmt.Errorf("扩展券阶段不匹配，当前需要第%d阶段扩展券；未扣除道具", level+1)
	}
	out.Quantity--
	if out.Quantity == 0 {
		_, e = tx.ExecContext(ctx, `DELETE FROM stackable_items WHERE character_id=? AND slot=?`, role, slot)
	} else {
		_, e = tx.ExecContext(ctx, `UPDATE stackable_items SET quantity=? WHERE character_id=? AND slot=?`, out.Quantity, role, slot)
	}
	if e != nil {
		return out, level, e
	}
	level++
	if _, e = tx.ExecContext(ctx, `INSERT INTO inventory_expansion_v110 VALUES(?,?) ON CONFLICT(character_id) DO UPDATE SET level=excluded.level`, role, level); e != nil {
		return out, 0, e
	}
	return out, level, tx.Commit()
}
