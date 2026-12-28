// [115US-NEW:raid-settlement] 二开新增（上游基线无此文件）
package main

// 通用团本（雾神 93 / 人造神纳波尔 98,107 / 雾岚黄昏战 111）的通关结算。
//
// 这一条链在 1105 之前只有零件、没有触发点：
//   - internal/workflow/raid_source_rewards.go 的 Freeze/Claim/Recover 全套事务
//     （奖池按源抽、幂等键带 run、周配额在事务内复查）早已就绪，但网关只在
//     登录时调 RecoverPersonal，FreezePersonal 全仓只有测试在用；
//   - workflow.SourceRaidAdmission（周配额预检）同样只有测试在调。
// ⇒ 玩家打完战场房只拿到普通副本结算（经验＋掉落），团本自己的奖励永远不
//   冻结、周配额永远不消耗。本文件补的就是这个触发点。
//
// 结算触发点为什么用 [MINIMAL DUNGEON CLEAR COUNT]：
//   巴卡尔能判终局是因为 bakal.etc 自己声明了 [FINAL CLEAR DUNGEON] 与
//   [SETTLEMENT DUNGEON]（internal/catalog/bakal_raid.go:243/246）；本目录里
//   四个通用团本源**都没有**这两行（内层 PVF 全 tag 扫描实测），只有每个
//   [PHASE] 块的 [MINIMAL DUNGEON CLEAR COUNT]（93/98/107/111 = 2）。挑某间房
//   当「终局房」就是 Go 侧造规则，所以资格线只能按源声明的通关数走。
//
// 为什么不改普通结算：战场房今天走通用管线（N31/N34/N35/N261＋经验＋掉落）是
// 能出结果的。这里只在通用结算之后**追加**团本 parcel 与背包刷新，不替换、
// 不拦截，避免把已经可用的结果打回去。
//
// 为什么不发 N588：588 的读者 0x144CE4E00（u8,u8,u32,u16,u8,u8）与现网巴卡尔
// 真帧逐字节一致，但 BakalFinalClearResultFrame 的 p[0]=2 来自「完整抓取的
// 终局结果分支2」，属巴卡尔样本；通用团本在通用结算里已经拿到结算面板，再叠
// 一条语义未证的 588 属于猜包。故本批不发。
//
// 事件为什么走 pending 列表：worldSession 自己没有 event 句柄（全仓 0 处
// w.event(），事件一律由持有 client.event 的调用方发出。completeDungeon 的
// 调用链有 event、它自己没有，所以这里把结算事件暂存到会话上，由
// tickRaidRun（每秒、握有 client.event）冲走，不改动 completeDungeon 的签名。

import (
	"context"
	"dfolan/internal/catalog"
	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
	"dfolan/internal/legion"
	"dfolan/internal/workflow"
	"errors"
	"fmt"
	"log"
	"time"
)

// 每次实际开战有独立的服务端流水；攻坚队编号重启后可复用，不能作为奖励幂等键。
func raidSettlementRunID(run *legion.RaidRun) string {
	return run.SettlementID()
}

func (w *worldSession) noteRaidSettlement(event map[string]any) {
	if w == nil || event == nil {
		return
	}
	w.raidPendingEvents = append(w.raidPendingEvents, event)
}

// raidDrainSettlementEvents 由 tickRaidRun 调用，把暂存的结算事件交给连接层。
func (w *worldSession) raidDrainSettlementEvents(emit func(map[string]any)) {
	if w == nil || len(w.raidPendingEvents) == 0 {
		return
	}
	if emit != nil {
		for _, event := range w.raidPendingEvents {
			emit(event)
		}
	}
	w.raidPendingEvents = nil
}

// settleRaidBattleRoom 在战场房通关后兑现团本自己的资格奖励。
// 返回追加的下行帧。未开战、或还没到源声明的通关数时返回 nil（普通结算照常）。
func (w *worldSession) settleRaidBattleRoom(now time.Time) ([]outboundPacket, error) {
	if w.raidRun == nil || w.activeDungeon == nil || w.raidSettled {
		return nil, nil
	}
	id := w.activeDungeon.Definition.ID
	qualified, clears := w.raidRun.RecordClear(id)
	if !qualified {
		w.noteRaidSettlement(map[string]any{"kind": "raid_battle_room_cleared", "raid_id": w.raidTeamID(), "dungeon": id, "clears": clears, "minimum_clear": w.raidRun.MinimumClear(), "character_id": w.role.ID})
		return nil, nil
	}
	// 资格线只兑现一次：无论后面冻结成功还是被周配额挡住，同一场都不再重试，
	// 否则每次死亡上报都会再撞一次配额。
	w.raidSettled = true
	return w.settleRaidRewards(id, clears, now)
}

// settleRaidRewards 冻结并领取本次资格奖励。
func (w *worldSession) settleRaidRewards(id uint32, clears uint32, now time.Time) ([]outboundPacket, error) {
	entry, mode := w.raidEntry, w.raidMode
	if entry == nil || mode == "" || w.store == nil || w.loot == nil {
		// 开战放行过却没有入口/难度对＝接线缺陷，不能静默吞掉资格线。
		return w.raidSettlementRewardsUnavailable(id, clears)
	}
	if entry.SourceRules == nil {
		// 两类成因分开说，不要把「没接到奖励树」也说成「共享奖池」：
		//   - 狄瑞吉（112/120）：奖励树在 CTP 源里，共享 squad_item 池的
		//     「每个玩家该拿几件」源里没有声明，DelezieRewardService 要求
		//     每个池都给出一行 ⇒ 只能显式说明，不能替源决定。
		//   - 其它（源没解析出奖励树）：按未接通说明，不冒充前一种结论。
		if entry.Delezie != nil {
			return w.raidBoundaryEmit(id, clears, fmt.Sprintf(delezieSharedPoolReason, clears))
		}
		return w.raidBoundaryEmit(id, clears, fmt.Sprintf("该团本未解析出可发放的奖励树（源=%s），本轮不发放；战场房通关不受影响（已清 %d 间）。", raidSettlementEntrySource(entry), clears))
	}
	source := w.loot.Catalog.Source
	rules := entry.SourceRules
	run := raidSettlementRunID(w.raidRun)
	awarder := &inventory.Awarder{Catalog: w.loot.Catalog, Rules: w.loot.BagRules, Equipment: w.loot.Equipment}
	svc := &workflow.SourceRaidRewardService{Store: w.store, Awarder: awarder, Boxes: w.loot.RewardBoxes}
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	// PC 网吧加成需要网吧身份来源，现网未取证 ⇒ 恒按 false，让源里声明的
	// pcroom_card 池自然跳过，而不是替客户端决定它有没有资格。
	saved, plan, err := svc.FreezePersonal(ctx, w.role, source, rules, mode, run, false, now)
	if err != nil {
		quota := errors.Is(err, workflow.ErrSourceRaidWeeklyLimit)
		w.noteRaidSettlement(map[string]any{"kind": "raid_settlement_refused", "raid_id": w.raidTeamID(), "dungeon": id, "clears": clears, "character_id": w.role.ID, "weekly_limit": quota, "reason": err.Error()})
		if quota {
			return w.raidQuotaNotice()
		}
		log.Printf("raid settlement freeze failed: character=%d raid=%s dungeon=%d: %v", w.role.ID, run, id, err)
		return nil, nil
	}
	if saved.ID != 0 {
		saved.WireID = w.role.WireID
		w.role = saved
	}
	saved, receipt, err := svc.ClaimPersonal(ctx, w.role, plan.Scope, run)
	if err != nil {
		// 冻结已落库：下一次进场由 recoverSourceRaidRewards 补发。
		// 这里只把可见结果降级为「稍后到账」，不回滚、不重复抽。
		w.noteRaidSettlement(map[string]any{"kind": "raid_settlement_claim_pending", "raid_id": w.raidTeamID(), "dungeon": id, "run": run, "error": err.Error(), "character_id": w.role.ID})
		return nil, nil
	}
	if saved.ID != 0 {
		saved.WireID = w.role.WireID
		w.role = saved
	}
	if len(receipt) == 0 && len(plan.Products) > 0 {
		return nil, fmt.Errorf("raid settlement froze %d products but committed none", len(plan.Products))
	}
	w.noteRaidSettlement(map[string]any{"kind": "raid_settlement_committed", "raid_id": w.raidTeamID(), "dungeon": id, "run": run, "mode": mode, "source": rules.Header.Path, "clears": clears, "minimum_clear": w.raidRun.MinimumClear(), "personal_rows": len(plan.Draw.Personal), "deferred_rows": len(plan.Draw.Deferred), "products": len(plan.Products), "character_id": w.role.ID})
	log.Printf("团本资格奖励已结算：角色=%d 团本=%s 模式=%s 房间=%d 通关=%d/%d 奖池=%d 件=%d",
		w.role.ID, rules.Header.Path, mode, id, clears, w.raidRun.MinimumClear(), len(plan.Draw.Personal), len(plan.Products))
	return w.raidInventoryRefresh()
}

// raidInventoryRefresh 用与分解/奥德赛同一口径把新背包推给客户端：
// N13 InventoryRestore（行集＋扩展位）。
func (w *worldSession) raidInventoryRefresh() ([]outboundPacket, error) {
	bag, err := inventory.ReadBag(w.role.State)
	if err != nil {
		return nil, err
	}
	body, err := protocol.InventoryRestore(bag.Rows(), bag.Expansion)
	if err != nil {
		return nil, err
	}
	return []outboundPacket{{"raid_settlement_inventory", 0, 13, body}}, nil
}

// raidQuotaNotice 用现网已证的 NOTI488 原生文本弹窗说明周配额到顶
// （与副本门票不足、开战阻断同一条链路）。
func (w *worldSession) raidQuotaNotice() ([]outboundPacket, error) {
	body, err := protocol.TextDialogNotice("本周该团本的通关奖励次数已用完，下周重置。")
	if err != nil {
		return nil, nil
	}
	return []outboundPacket{{"raid_settlement_weekly_limit", 0, 488, body}}, nil
}

// delezieSharedPoolReason 说明狄瑞吉为什么本批不发奖：仓里已有的两套服务对
// 共享 squad_item 行的口径互相矛盾——SourceRaidRewardPlan 注释写明「shared rows
// are obligations for a raid-wide owner, never personal products」并只展开个人行，
// 而 DelezieRewardService.FreezeResolvedAwards 把 plan.Common 也展开进同一个
// plan.Products。现网只有单人样本，证不到「每个玩家该拿几件」，所以两种都不能
// 挑一个当默认。业主 2026-11-02 口径同样把狄瑞吉物件/机制排除在首版之外。
const delezieSharedPoolReason = "该团本的奖励树含共享奖池，源未声明每人件数（仓内两套服务对此口径相反），本轮不发放；战场房通关与周配额不受影响（已清 %d 间）。"

// raidSettlementRewardsUnavailable 说明「开战放行过、但会话上没有可用的入口/
// 难度对」：这只可能来自接线缺陷，必须留事件而不是静默吞掉资格线。
func (w *worldSession) raidSettlementRewardsUnavailable(id uint32, clears uint32) ([]outboundPacket, error) {
	reason := fmt.Sprintf("该团本开战时未绑定入口或难度，本轮无法确定奖励树（源=%s）；战场房通关不受影响（已清 %d 间）。", raidSettlementEntrySource(w.raidEntry), clears)
	return w.raidBoundaryEmit(id, clears, reason)
}

// raidBoundaryEmit 把「发不出团本奖励」变成可见说明＋事件。reason 必须是已经
// 成形的文本：这里不再二次 Sprintf，否则源路径里的百分号会被当成格式串吃掉。
func (w *worldSession) raidBoundaryEmit(id uint32, clears uint32, reason string) ([]outboundPacket, error) {
	w.noteRaidSettlement(map[string]any{"kind": "raid_settlement_boundary", "raid_id": w.raidTeamID(), "dungeon": id, "clears": clears, "character_id": w.role.ID, "reason": reason})
	body, err := protocol.TextDialogNotice(reason)
	if err != nil {
		return nil, nil
	}
	return []outboundPacket{{"raid_settlement_boundary", 0, 488, body}}, nil
}

// raidTeamID 只用于事件字段，缺失时给 0 而不是伪造。
func (w *worldSession) raidTeamID() uint32 {
	if w.raidRecruitment == nil {
		return 0
	}
	return w.raidRecruitment.ID
}

// raidSettlementEntrySource 供诊断与说明文本：本次结算读的是哪一份入口源。
func raidSettlementEntrySource(entry *catalog.RaidEntrance) string {
	if entry == nil {
		return "未知"
	}
	return entry.Path
}
