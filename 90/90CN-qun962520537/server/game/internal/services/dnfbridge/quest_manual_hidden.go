package dnfbridge

// 任务手册“已完成”记录隐藏规则（内辅/GM 清外传 force_all）。
//
// 背景：force_all（外传券/GM fallback/内辅清外传）把 [side] 外传任务批量写成
// completed + reward_state=granted，但客户端任务手册「外传」页仍会显示这些
// “已完成（绿色勾）”记录，玩家要求清完后彻底看不到。
//
// 服务端**不能删 DB 行**：删掉后 op21 可接受列表会把它当成“可接取”任务重新
// 推给客户端（手册里再次出现，语义更糟）；客户端也没有“已删除”状态。
// 因此采用“保留 completed、但从 op356 已完成任务表里隐藏”的方案：
//   - op21 可接受列表基于 DB completed 集合 → 不会重新出现；
//   - op574 进行中快照只包含 active → 不含；
//   - op356 已完成位图跳过带 force_all 标记的任务 → 客户端手册不再显示。
//
// 只隐藏“确定是批量强制完成”的记录（auto_complete_reason 为 force_all 标记），
// 不影响正常完成/主线的已完成记录。
//
// **例外：团本频道门禁任务**（PVF `etc/enterablespecialchannel.etc` 的
// [anton]/[luke]/[fiendwar]，当前 12829/2903/8641）。这类任务同时是客户端进入
// 安徒恩/卢克/超时空团队模式频道的本地判定依据：隐藏它 = 客户端已完成位图永久
// 为 0，即使 DB 里是 completed、玩家用外传完成券“清完”后频道也永远进不去
// （「若想进入安徒恩团队模式频道……」公告）。因此门禁任务即使带 force_all 标记，
// 也**不隐藏**——代价是该门禁任务在任务手册里仍显示绿色勾（玩家可感知），
// 这是“频道可用”优先的正确取舍。门禁清单由调用方按 PVF 传入，服务端不硬编码。

import dnfrepo "longheng.io/server/internal/modules/dnf/repository"

const (
	// externalForceClearedReason 是 external_coupon_force.go 中 force_all planner
	// 写入的 auto_complete_reason（内辅 exclear 与 GM force_all 共用）。
	externalForceClearedReason = "external_story_force_all_no_reward"
	// assistExternalHiddenExtra 预留给后续“显式隐藏”标记（当前未写入）。
	assistExternalHiddenExtra = "assist_exclear_hidden"
	// saintHornMapGateQuestID 是“前往圣者之鸣号”任务。它不是团本频道门禁，
	// 但客户端圣者之鸣号入口会查 op356 已完成位图；force_all 把它隐藏后，
	// 客户端会一直提示“需完成前往圣者之鸣号”，所以必须保留在已完成位图里。
	saintHornMapGateQuestID int64 = 6928
)

// forceClearedQuestHiddenFromManual 报告该已完成任务是否应从客户端任务手册的
// “已完成”记录（op356 已完成位图）中隐藏。
//
// channelGating 是 PVF 声明的团本频道门禁任务 id 集合（见
// raid_quest_bypass_projection.go）；命中集合的门禁任务一律不隐藏，避免
// “清外传后频道门禁在客户端永久不通过”。传入 nil 等价于改动前的纯隐藏规则。
func forceClearedQuestHiddenFromManual(questID int64, state dnfrepo.QuestState, channelGating map[int64]struct{}) bool {
	if _, gating := channelGating[questID]; gating {
		return false
	}
	// 城镇/地图入口门禁与团本频道门禁同理：隐藏后客户端永远进不去。
	if questID == saintHornMapGateQuestID {
		return false
	}
	if state.Extra == nil {
		return false
	}
	if state.Extra[assistExternalHiddenExtra] == "true" {
		return true
	}
	return state.Extra["auto_complete_reason"] == externalForceClearedReason
}
