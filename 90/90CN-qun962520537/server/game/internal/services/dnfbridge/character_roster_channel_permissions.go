package dnfbridge

import (
	"context"

	dnfquest "longheng.io/server/internal/modules/dnf/quest"
	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

// 本函数是团本频道可见位与卢克选角准入**唯一**的任务完成度读取点：
//   - character_roster_channel_permissions.go 的展示位（安徒恩/卢克/超时空）；
//   - luke_channel_selection.go 的选角准入（卢克 2903）。
//
// DNFBRIDGE_RAID_BYPASS_QUEST_REQUIREMENTS=on 时，这里把三个团本频道权限
// 直接投影为 true，即只跳过「任务完成度」这一项判断（见 raid_quest_bypass.go）。
// 材料、门票、每日/每周次数、等级、人数、频道类型与 ID 等其它准入校验都不在
// 本函数内，也不会被该开关影响。默认 off 时行为与改动前一致。
func (s *Service) currentRosterSpecialChannelPermissions(ctx context.Context, characters []dnfrepo.CharacterRecord) map[string]dnfquest.SpecialChannelPermission {
	permissions := make(map[string]dnfquest.SpecialChannelPermission)
	if s == nil || len(characters) == 0 {
		return permissions
	}
	s.initialEquipmentMu.Lock()
	source, err := s.initialEquipmentArchiveLocked()
	s.initialEquipmentMu.Unlock()
	if err != nil {
		s.logPacketEvent("game-roster-channel-permission-unavailable", "reason", "pvf_source", "error", err)
		return permissions
	}
	rule, err := dnfquest.LoadSpecialChannelRule(source)
	if err != nil {
		s.logPacketEvent("game-roster-channel-permission-unavailable", "reason", "pvf_entry_quest_rule", "error", err)
		return permissions
	}
	if raidQuestRequirementsBypassed() {
		all := dnfquest.SpecialChannelPermission{Anton: true, Luke: true, FiendWar: true}
		skipped := int64ListText([]int64{rule.AntonQuestID, rule.LukeQuestID, rule.FiendWarQuestID})
		for _, character := range characters {
			permissions[character.CharacterID] = all
			s.logGameEvent(nil, "game-raid-quest-bypass",
				append(raidQuestBypassLogFields("roster_channel_permission"),
					"character_id", character.CharacterID,
					"anton_quest_id", rule.AntonQuestID,
					"luke_quest_id", rule.LukeQuestID,
					"fiendwar_quest_id", rule.FiendWarQuestID,
					"skipped_quest_ids", skipped,
					"anton", true,
					"luke", true,
					"fiendwar", true,
				)...)
		}
		return permissions
	}
	repos, ok := s.repositoryGroupFor(ctx)
	if !ok || repos.Quest == nil {
		return permissions
	}
	catalog, err := s.loadQuestCatalog(ctx)
	if err != nil {
		s.logPacketEvent("game-roster-channel-permission-unavailable", "reason", "quest_catalog", "error", err)
		return permissions
	}
	for _, character := range characters {
		record, found, err := repos.Quest.Load(ctx, character.CharacterID)
		if err != nil || !found || record.CharacterID != character.CharacterID {
			if err != nil {
				s.logPacketEvent("game-roster-channel-permission-unavailable", "char_id", character.CharacterID, "reason", "quest_repository", "error", err)
			}
			continue
		}
		permission := catalog.SpecialChannelPermissionForRecord(rule, record)
		permissions[character.CharacterID] = permission
		s.logPacketEvent("game-roster-channel-permission-projected", "char_id", character.CharacterID, "anton_quest_id", rule.AntonQuestID, "luke_quest_id", rule.LukeQuestID, "fiendwar_quest_id", rule.FiendWarQuestID, "anton", permission.Anton, "luke", permission.Luke, "fiendwar", permission.FiendWar, "source", dnfquest.SpecialChannelRulePath)
	}
	return permissions
}
