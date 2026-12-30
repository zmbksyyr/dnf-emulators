package dnfbridge

import (
	"context"
	"time"

	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

// repairGrantedActiveQuestStates 是全服兜底：任务结算回执已经写入
// reward_state=granted（材料、金币、开槽位都已提交），但状态行仍停在
// active 时，把它修正为 completed。
//
// 现场（2026-12-01，角色 9 驱魔）：
//   - 2636 耳环开槽任务：status=active，但 settlement_receipt_v1 已存在，
//     100 万金币/材料已扣，ex_equip_slot_stat 已含 bit16；
//   - 650 魔法石槽任务同样 granted+active。
//
// 这类行再次完成会被“奖励已发放”的幂等保护拒绝，客户端却一直显示任务
// 未完成。这里只改状态，不再发奖、不再扣材料；回执保留用于审计。
//
// 触发点：登录/回选角下发的 active quest snapshot。每次只扫当前角色的
// 内存记录，命中才写一次 DB；正常角色零额外 SQL。
func (s *Service) repairGrantedActiveQuestStates(
	session *gameSession,
	repos dnfrepo.Group,
	record *dnfrepo.QuestRecord,
) {
	if s == nil || record == nil || record.PlanningPartial || repos.Quest == nil {
		return
	}
	now := time.Now().UTC()
	changed := make([]dnfrepo.QuestField, 0, 2)

	repair := func(states map[int64]dnfrepo.QuestState) bool {
		if len(states) == 0 {
			return false
		}
		dirty := false
		for questID, state := range states {
			if state.Extra["reward_state"] != "granted" {
				continue
			}
			switch state.Status {
			case "completed", "done", "cleared":
				continue
			}
			previousStatus := state.Status
			state.Status = "completed"
			state.ProgressValue = 0
			state.UpdatedAt = now
			states[questID] = state
			dirty = true
			s.logGameEvent(session, "game-quest-granted-active-repaired",
				"char_id", record.CharacterID,
				"quest_id", questID,
				"previous_status", previousStatus,
				"reason", "reward_state_granted_but_status_not_completed")
		}
		return dirty
	}

	if repair(record.States) {
		changed = append(changed, dnfrepo.QuestFieldStates)
	}
	if repair(record.Progress) {
		changed = append(changed, dnfrepo.QuestFieldProgress)
	}
	if len(changed) == 0 {
		return
	}

	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	if err := dnfrepo.SaveQuestFields(ctx, repos.Quest, *record, changed...); err != nil {
		s.logGameEvent(session, "game-quest-granted-active-repair-save-failed",
			"char_id", record.CharacterID,
			"fields", len(changed),
			"error", err)
		return
	}
	s.logGameEvent(session, "game-quest-granted-active-repair-saved",
		"char_id", record.CharacterID,
		"fields", len(changed))
}
