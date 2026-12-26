package characters

import (
	"context"
	"database/sql"
	"fmt"
)

// Exact55 146d86910 initializes 14e58eff0 (17 rows, stride16). These are
// EXE capacities, not invented PVF values. 146463e40 sends CMD400 with the
// bag slot of 2660237: safe_next_upgradekit.stk, [upgrade cargo].
var vaultCapacities55 = [...]uint16{8, 24, 40, 56, 72, 88, 104, 120, 136, 152, 168, 184, 200, 216, 232, 248, 264}

// UpgradeVault consumes exactly one verified ticket and persists capacity in
// the same transaction. It does not recreate or move any stored item.
func (s *Store) UpgradeVault(ctx context.Context, role int64, slot uint16) (Item, uint16, error) {
	out := Item{Slot: slot}
	if role <= 0 {
		return out, 0, fmt.Errorf("请选择角色后再扩充金库")
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return out, 0, e
	}
	defer tx.Rollback()
	if e = s.ensureVaultTables(ctx, tx); e != nil {
		return out, 0, e
	}
	capacity, e := s.vaultSlots(ctx, tx, role)
	if e != nil {
		return out, 0, e
	}
	stage := -1
	for i, n := range vaultCapacities55 {
		if n == capacity {
			stage = i
			break
		}
	}
	if stage < 0 {
		return out, capacity, fmt.Errorf("当前金库容量不匹配客户端档位，未扣除道具")
	}
	if stage+1 >= len(vaultCapacities55) {
		return out, capacity, fmt.Errorf("金库已达到当前客户端容量上限")
	}
	e = tx.QueryRowContext(ctx, `SELECT template,quantity FROM stackable_items WHERE character_id=? AND slot=?`, role, slot).Scan(&out.Template, &out.Quantity)
	if e == sql.ErrNoRows {
		return out, capacity, fmt.Errorf("缺少金库升级工具，请先将工具放入背包")
	}
	if e != nil {
		return out, capacity, e
	}
	// Generic ticket50 has no action; its PVF explain explicitly targets24.
	// Do not infer arbitrary event-ticket compatibility from their names.
	if out.Quantity == 0 || (out.Template != 2660237 && !(out.Template == 50 && stage == 0)) {
		return out, capacity, fmt.Errorf("此道具不适用于当前金库升级档位，未扣除道具")
	}
	out.Quantity--
	if out.Quantity == 0 {
		_, e = tx.ExecContext(ctx, `DELETE FROM stackable_items WHERE character_id=? AND slot=?`, role, slot)
	} else {
		_, e = tx.ExecContext(ctx, `UPDATE stackable_items SET quantity=? WHERE character_id=? AND slot=?`, out.Quantity, role, slot)
	}
	if e != nil {
		return out, capacity, e
	}
	next := vaultCapacities55[stage+1]
	if _, e = tx.ExecContext(ctx, `UPDATE character_vaults SET slots=? WHERE character_id=?`, next, role); e != nil {
		return out, capacity, e
	}
	if e = tx.Commit(); e != nil {
		return out, capacity, e
	}
	return out, next, nil
}
