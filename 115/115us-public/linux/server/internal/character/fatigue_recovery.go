package character

import (
	"context"
	"dfolan/internal/catalog"
	"dfolan/internal/inventory"
	"encoding/json"
	"fmt"
	"strings"
	"time"
)

// CMD507 action 54 is the observed fatigue-potion form. Other action values
// (including the quest airship communicator's action 206) use the same opcode.
// Only an expert town potion or a nostrum recovery can be consumed here.
func (s *FatigueService) RecoverPotion(ctx context.Context, role Character, c catalog.LootCatalog, slot uint16, now time.Time) (Character, FatigueState, error) {
	var fp FatigueState
	b, e := inventory.ReadBag(role.State)
	if e != nil {
		return role, fp, e
	}
	var template uint32
	for _, it := range b.Items {
		if it.Slot == slot {
			template = it.Template
			break
		}
	}
	if template == 0 {
		return role, fp, fmt.Errorf("fatigue potion slot empty")
	}
	item, ok := c.Items[template]
	if !ok || c.Source.SaveIdentity() != role.ConfigVersion {
		return role, fp, fmt.Errorf("fatigue potion source missing")
	}
	if item.StackableType != "[expert town potion]" && !strings.Contains(item.Script.Path, "nostrum_recovery") {
		return role, fp, fmt.Errorf("fatigue potion policy mismatch")
	}
	// >>> [115US-MOD:fatigue] 疲劳度
	// 恢复量必须读真正的脚本 Cells：runtime details 开启时 item.Script 只带
	// 路径（SupplementItemIndex 的懒加载形态），Cells 为空会让 [add fatigue]
	// 永远解析不到、恒走默认 30 点（10.20 玩家反馈：药水说明 156 实只回 30）。
	script := item.Script
	// <<< [115US-MOD:fatigue]
	if c.HasRuntimeDetails() {
		// >>> [115US-MOD:fatigue] 疲劳度
		rec, err := c.ItemScript(template)
		// <<< [115US-MOD:fatigue]
		if err != nil {
			return role, fp, err
		}
		// >>> [115US-MOD:fatigue] 疲劳度
		script = rec
		// <<< [115US-MOD:fatigue]
	}
	amount := uint16(30)
	values := map[string]int32{}
	// >>> [115US-MOD:fatigue] 疲劳度
	for i, t := range script.Cells {
		if i+1 < len(script.Cells) && script.Cells[i+1].Type == 0 {
			values[t.Text] = script.Cells[i+1].Value
			// <<< [115US-MOD:fatigue]
		}
	}
	if v, ok := values["[add fatigue]"]; ok && v > 0 {
		amount = uint16(v)
	}
	// >>> [115US-MOD:fatigue] 疲劳度
	// 源脚本 [total usable count] 是单件物品的可用次数（用一次即消耗），不是每日次数；
	// 药水说明写明「每天可多次使用」，所以这里不设每日上限（DailyUses 0 = 不限），
	// 仅保留 [cool time] 对应的冷却，避免同一瞬间重复吃。
	r := FatigueRecovery{Day: s.day(now), Limit: s.Rules.DailyLimit, Amount: amount, Template: template, DailyUses: 0, Cooldown: 10 * time.Second, Now: now}
	// <<< [115US-MOD:fatigue]
	saved, fatigue, err := s.Store.RecoverFatigue(ctx, role.AccountID, role.ID, role.ConfigVersion, r, func(current Character) (json.RawMessage, error) {
		b, e := inventory.ReadBag(current.State)
		if e != nil {
			return nil, e
		}
		b, _, e = b.Consume(c, slot, template)
		if e != nil {
			return nil, e
		}
		return inventory.SaveBag(current.State, b)
	})
	if err == nil {
		saved.WireID = role.WireID
	}
	return saved, fatigue, err
}
