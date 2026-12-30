package dnfbridge

import (
	"context"
	"fmt"
	"strconv"

	"longheng.io/server/internal/modules/dnf/dnfenum"
	dnfquest "longheng.io/server/internal/modules/dnf/quest"
	"longheng.io/server/internal/modules/dnf/raid"
)

// Caller holds raidMu and has already authenticated the frozen member accounts.
// Completed quests are read here; inventory holdings are checked under the same
// row locks as ticket consumption, so a late transfer cannot authorize a start.
//
// 两处测试服开关只影响本函数的两条独立判断：
//
//   - DNFBRIDGE_RAID_BYPASS_QUEST_REQUIREMENTS=on 时跳过「全队完成
//     2903 + 12830」的任务完成度校验（见 raid_quest_bypass.go）；
//   - DNFBRIDGE_LUKE_REQUIRED_ITEM_COUNT=0 时不再要求持有 PVF 配置的
//     卢克入场材料（光之根源 10159142 × 40）。
//
// 门票（admission rule 的 10159649 × 1）、次数、等级、人数等校验都不在这里，
// 也不受上述开关影响。
func (s *Service) currentRaidHoldingRequirements(ctx context.Context, session *gameSession, state runtimeRaidState) ([]raid.AdmissionRule, error) {
	if s.options.currentClientVersion != "official-24.9" || session.channel.Type != dnfenum.HiddenRaidType {
		return nil, nil
	}
	s.initialEquipmentMu.Lock()
	source, err := s.initialEquipmentArchiveLocked()
	s.initialEquipmentMu.Unlock()
	if err != nil {
		return nil, err
	}
	rule, err := dnfquest.LoadLukeEntryRequirement(source)
	if err != nil {
		return nil, err
	}
	if raidQuestRequirementsBypassed() {
		s.logGameEvent(session, "game-raid-quest-bypass",
			append(raidQuestBypassLogFields("luke_start"),
				"raid", "luke",
				"raid_key", state.RaidKey,
				"character_ids", runtimeRaidMemberIDsText(state),
				"skipped_quest_ids", int64ListText([]int64{rule.QuestID, rule.AntonQuestID}),
				"quest_check", "LukeEntryQuestsCompleted",
			)...)
	} else {
		catalog, err := s.loadQuestCatalog(ctx)
		if err != nil {
			return nil, err
		}
		repos, ok := s.repositoryGroupFor(ctx)
		if !ok || repos.Quest == nil {
			return nil, fmt.Errorf("Luke entry quest repository unavailable")
		}
		for _, member := range state.Members {
			id := strconv.Itoa(int(member.CharID))
			record, found, err := repos.Quest.Load(ctx, id)
			if err != nil {
				return nil, err
			}
			if !found || record.CharacterID != id || !catalog.LukeEntryQuestsCompleted(rule, record) {
				return nil, fmt.Errorf("Luke entry quests incomplete for member %s", id)
			}
		}
	}
	count, overridden := raidLukeRequiredItemCount(rule.Count)
	if overridden {
		s.logGameEvent(session, "game-raid-luke-required-item-count",
			"raid_key", state.RaidKey,
			"character_ids", runtimeRaidMemberIDsText(state),
			"item_id", rule.ItemID,
			"pvf_count", rule.Count,
			"effective_count", count,
			"env", raidLukeRequiredItemCountEnv,
			"source", "service_override")
	}
	if count <= 0 || rule.ItemID <= 0 {
		// 数量为 0 表示不再要求持有该材料；门票仍由 admission rule 校验并扣除。
		s.logGameEvent(session, "game-raid-luke-holding-requirement-skipped",
			"raid_key", state.RaidKey,
			"character_ids", runtimeRaidMemberIDsText(state),
			"item_id", rule.ItemID,
			"pvf_count", rule.Count,
			"effective_count", count,
			"env", raidLukeRequiredItemCountEnv)
		return nil, nil
	}
	return []raid.AdmissionRule{{ItemID: uint32(rule.ItemID), Count: count}}, nil
}
