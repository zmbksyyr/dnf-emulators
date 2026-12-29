package characters

import (
	"context"
	"database/sql"
	"fmt"
)

// GrantBagItem 把一件**来源明确写死的可堆叠奖励**放进背包,bid 由调用方给。
//
// 为什么不是 Collect:Collect 走的是装备页(items 表 9-64),而奥德赛的创建/
// 升级奖励在当前 PVF 里全是 stackable(10417791 = [booster selection]、
// 10419348 = [booster]、10420561 = [booster]),必须落在它们自己的消耗品页,否则
// 客户端会判"该格不允许此物品"。页段由物品自己的 [stackable type] 经
// StackableSlotRange 换算,本函数不认识任何具体物品号。
//
// origin 是幂等凭据:同一个 origin 重复调用只发一次,并回同一格(和
// CollectStackable 的 stackable_pickups 一个思路,只是不要求来源写 stack limit——
// 奥德赛这几件货的脚本里就没有 [stack limit],按 0=不限叠处理)。
func (s *Store) GrantBagItem(ctx context.Context, role int64, origin string, template, quantity, stackLimit uint32, kind string) (Item, error) {
	out := Item{Template: template}
	if quantity == 0 {
		return out, fmt.Errorf("invalid source bag reward")
	}
	slotMin, slotMax, ok := StackableSlotRange(kind)
	if !ok {
		return out, fmt.Errorf("bag reward %d kind %q has no sourced bag page", template, kind)
	}
	if _, e := s.db.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS bag_rewards(character_id INTEGER NOT NULL,origin TEXT NOT NULL,slot INTEGER NOT NULL,template INTEGER NOT NULL,quantity INTEGER NOT NULL,PRIMARY KEY(character_id,origin))`); e != nil {
		return out, e
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return out, e
	}
	defer tx.Rollback()
	var stored uint32
	e = tx.QueryRowContext(ctx, "SELECT slot,template,quantity FROM bag_rewards WHERE character_id=? AND origin=?", role, origin).Scan(&out.Slot, &stored, &out.Quantity)
	if e == nil {
		if stored != template {
			return out, fmt.Errorf("bag reward receipt conflict")
		}
		return out, tx.Commit()
	}
	if e != sql.ErrNoRows {
		return out, e
	}
	used, e := usedBagSlots(ctx, tx, role)
	if e != nil {
		return out, e
	}
	row, e := placeStackable(ctx, tx, role, template, quantity, stackLimit, slotMin, slotMax, used)
	if e != nil {
		return out, e
	}
	if _, e = tx.ExecContext(ctx, "INSERT INTO bag_rewards VALUES(?,?,?,?,?)", role, origin, row.Slot, row.Template, row.Quantity); e != nil {
		return out, e
	}
	return row, tx.Commit()
}
