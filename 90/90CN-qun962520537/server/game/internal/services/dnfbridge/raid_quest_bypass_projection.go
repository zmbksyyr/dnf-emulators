package dnfbridge

import (
	dnfquest "longheng.io/server/internal/modules/dnf/quest"
)

// 客户端团队频道门禁在「已完成任务位图」上的两档处理。
//
// 背景：客户端在进入安徒恩 / 卢克 / 超时空团队模式频道前，用的是**客户端本地的
// 已完成任务位图**（S2C op356 / 0x164，见 scene_clear_quest_list.go 的
// currentClearQuestListMsgID）来判定频道门禁任务是否完成，而不是看服务端的准入
// 结果。服务端 DNFBRIDGE_RAID_BYPASS_QUEST_REQUIREMENTS=on 只跳过服务端自己的
// 准入校验（raid_luke_entry_requirements.go / character_roster_channel_permissions.go），
// 若不处理客户端位图，仍会弹
// 「若想进入安徒恩团队模式频道，需要先完成……外传异次元的安徒恩……」公告。
//
// 这里分两档：
//
//	A（始终生效，修根）：频道门禁任务**不再**被"清外传 force_all 隐藏规则"从
//	   op356 位图里抹掉。force_all 的隐藏本来只为让任务手册不显示绿勾，但它同时
//	   把门禁任务从客户端已完成表里藏掉，导致玩家用外传完成券清完之后频道永久
//	   进不去（DB 是 completed，客户端以为没完成）。
//	B（DNFBRIDGE_RAID_BYPASS_QUEST_REQUIREMENTS=on 时才生效）：即便 DB 里没有
//	   门禁任务的完成记录，也把这几条门禁任务在 op356 位图里投影成已完成，和
//	   服务端"跳过团本前置任务校验"的语义对齐。
//
// 门禁任务 id 的权威来源是 PVF `etc/enterablespecialchannel.etc` 的
// [anton] / [luke] / [fiendwar]（由 quest.LoadSpecialChannelRule 解析），
// 服务端不硬编码具体 id。两档都只碰这几个**频道门禁任务**，其它任务的
// completed/active/隐藏 语义一律不动（不是全局伪造任务完成）。
//
// B 默认关：未设置 / off 时 forced 为空，op356 位图只受 A 影响（A 是缺陷修复，
// 只对 force_all 隐藏标记生效，正常完成/正常隐藏行为不变）。

// currentRaidChannelGatingProjection 返回本次 op356 位图构建要用的两组门禁任务 id：
//
//	gatingIDs          = 门禁清单（A：从 force_all 隐藏规则里豁免）
//	forcedCompletedIDs = 需要在位图里强制置 1 的清单（B：开关打开时等于 gatingIDs）
//
// PVF 不可用/规则非法时返回 (nil, nil)，调用方退化为改动前行为（只记审计事件）。
func (s *Service) currentRaidChannelGatingProjection() (gatingIDs []int64, forcedCompletedIDs []int64) {
	if s == nil {
		return nil, nil
	}
	gatingIDs = s.currentChannelGatingQuestIDs()
	if len(gatingIDs) == 0 {
		return nil, nil
	}
	if !raidQuestRequirementsBypassed() {
		return gatingIDs, nil
	}
	return gatingIDs, gatingIDs
}

// currentChannelGatingQuestIDs 读取 PVF 声明的团本频道门禁任务 id（A 档，始终生效）。
func (s *Service) currentChannelGatingQuestIDs() []int64 {
	s.initialEquipmentMu.Lock()
	source, err := s.initialEquipmentArchiveLocked()
	s.initialEquipmentMu.Unlock()
	if err != nil {
		s.logPacketEvent("game-raid-channel-gating-quests-unavailable",
			"source", "clear_quest_list_op356",
			"reason", "pvf_source",
			"error", err)
		return nil
	}
	rule, err := dnfquest.LoadSpecialChannelRule(source)
	if err != nil {
		s.logPacketEvent("game-raid-channel-gating-quests-unavailable",
			"source", "clear_quest_list_op356",
			"reason", "pvf_entry_quest_rule",
			"error", err)
		return nil
	}
	ids := raidQuestGateProjectionIDsFromRule(rule)
	// 卢克频道还有**第二条**门禁任务：`etc/enterablespecialchannel.etc` 的
	// `[lukeAntonQuest]`（线上 PVF = 12830「贪食之巨兽」）。`[luke]` 只声明 2903，
	// SpecialChannelRule 也只收这一条，于是客户端「卢克团队模式公共频道的入场条件」
	// 面板里第二条永远是未勾选 —— 玩家看到的就是"还有条件"。
	// 这里把 [lukeAntonQuest] 一并投影（与 2903 同档：A 档豁免隐藏、B 档投影已完成）。
	if entry, entryErr := dnfquest.LoadLukeEntryRequirement(source); entryErr == nil && entry.AntonQuestID > 0 {
		ids = appendRaidQuestGateID(ids, entry.AntonQuestID)
	} else if entryErr != nil {
		s.logPacketEvent("game-raid-channel-gating-quests-unavailable",
			"source", "clear_quest_list_op356",
			"reason", "luke_entry_quest_rule",
			"error", entryErr)
	}
	return ids
}

// appendRaidQuestGateID 追加一个门禁任务 id（范围校验 + 去重，语义同
// raidQuestGateProjectionIDsFromRule）。抽出来是为了让 [lukeAntonQuest] 复用同一套校验。
func appendRaidQuestGateID(ids []int64, id int64) []int64 {
	if id <= 0 || id >= int64(currentClearQuestListPayloadSize) {
		return ids
	}
	for _, existing := range ids {
		if existing == id {
			return ids
		}
	}
	return append(ids, id)
}

// raidQuestGateProjectionIDsFromRule 把 PVF 规则收敛成客户端位图可表达的 id 列表：
// 只保留 (0, currentClearQuestListPayloadSize) 范围内的正整数并去重，顺序为
// 安徒恩 → 卢克 → 超时空，保证日志与位图覆盖可复现。
func raidQuestGateProjectionIDsFromRule(rule dnfquest.SpecialChannelRule) []int64 {
	ids := make([]int64, 0, 3)
	seen := make(map[int64]struct{}, 3)
	for _, id := range []int64{rule.AntonQuestID, rule.LukeQuestID, rule.FiendWarQuestID} {
		if id <= 0 || id >= int64(currentClearQuestListPayloadSize) {
			continue
		}
		if _, duplicate := seen[id]; duplicate {
			continue
		}
		seen[id] = struct{}{}
		ids = append(ids, id)
	}
	return ids
}

// logRaidQuestBypassProjection 为一次 op356 门禁投影记审计事件：明确"只把频道
// 门禁任务投影成已完成"，材料/次数/等级/真实任务状态均不受影响。
func (s *Service) logRaidQuestBypassProjection(session *gameSession, source string, charID uint16, gatingIDs, forcedIDs []int64) {
	if s == nil || len(gatingIDs) == 0 {
		return
	}
	s.logGameEvent(session, "game-raid-quest-bypass",
		append(raidQuestBypassLogFields(source),
			"character_id", charID,
			"channel_gating_quest_ids", int64ListText(gatingIDs),
			"projected_completed_quest_ids", int64ListText(forcedIDs),
			"channel_quest_gate", "client_local_completed_bitmap_op356",
			"scope", "channel_entry_only",
		)...)
}

// channelGatingQuestIDSet 把 id 列表转成查询集合；空列表返回 nil（nil map 查询安全）。
func channelGatingQuestIDSet(questIDs []int64) map[int64]struct{} {
	if len(questIDs) == 0 {
		return nil
	}
	set := make(map[int64]struct{}, len(questIDs))
	for _, id := range questIDs {
		if id > 0 {
			set[id] = struct{}{}
		}
	}
	return set
}
