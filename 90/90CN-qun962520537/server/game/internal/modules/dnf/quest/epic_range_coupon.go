package quest

import (
	"strconv"
	"time"

	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

// CouponEpicLevelRangeMaxLevel 是"按任务等级区间清 epic 任务"券允许声明的最高
// 任务等级。现用真档 `Script.pvf` 里 `[epic]` 的 `[level]` 下限最高 89（见
// coupon_clear_real_pvf_test.go），因此 90 是安全上限；区间上限超过它一律拒绝，
// 避免把越界配置静默当成"清全部"。
const CouponEpicLevelRangeMaxLevel = 90

// epicLevelRangeClearable 是"任务完成券(Lv1~50)"这一族按等级区间清任务券的入选
// 规则。它只做"PVF 定义层面"的判定，不看任务是否已接取、前置是否完成——券的语义
// 是"把该等级区间内的 epic 任务全部标为已完成"，因此不像主线完成券那样沿前置链
// 做固定点推进。
//
//   - `[grade] [epic]`：只清主线（epic）；支线/成就/活动/转职任务一行都不造；
//   - `[level]` 下限落在 [levelMin, levelMax] 内（含两端）；真档里 `[level] 48 99`
//     这类开放式任务按其等级下限判定，48 在 1~50 内即入选；
//   - 活动任务、转职/觉醒任务（`[job change quest]`）、PVF 显式声明
//     `[disable quest clear]` 的任务不动：前两类由正常流程推进，第三类是 PVF
//     明确禁止被清任务券清除的；
//   - 职业/成长阶段谓词继续用共享的 definitionMatchesCharacter，避免把别的职业
//     分支的主线写进这个角色。
func epicLevelRangeClearable(definition Definition, character CharacterEligibility, levelMin, levelMax int) bool {
	return normalizeQuestTag(definition.Grade) == "epic" &&
		definition.LevelMin >= levelMin && definition.LevelMin <= levelMax &&
		!definition.IsEvent && definition.JobChangeQuest == 0 &&
		!definition.DisableQuestClear && definitionMatchesCharacter(definition, character)
}

// PlanEpicLevelRangeQuestClear 规划一次"任务完成券(Lv1~50)"的批量完成：
// 把 PVF `[level]` 下限落在 [levelMin, levelMax] 内的 `[epic]` 任务全部写成
// completed，并把被扫中父任务的 `[sub]` 子任务按同一套无奖励闭包一并关闭
// （否则客户端会留下"父已完成、子仍可接取"的死节点）。
//
// 与 PlanCouponMainQuestClear（主线完成券/任务手册）的区别只有一条：那条路径
// 沿 `[pre required quest]` 固定点推进，只清"从当前进度可安全到达"的主线；
// 本路径按用户要求"指定等级区间内的 epic 任务全部完成"，不要求前置已接取。
// 两条路径都不发任何奖励：couponMainQuestClearState 写 reward_state=granted，
// 经验/金币/物品/结算回执全部不写。
//
// 幂等：已经 completed 的行一个字节都不改；重复调用返回 ChangedFields 为空。
func (c *Catalog) PlanEpicLevelRangeQuestClear(
	record dnfrepo.QuestRecord,
	character CharacterEligibility,
	levelMin, levelMax int,
	clearedAt time.Time,
) (AutoCompleteMainPlan, error) {
	if c == nil {
		return AutoCompleteMainPlan{}, ErrCatalogEmpty
	}
	if levelMin < 1 || levelMax < levelMin || levelMax > CouponEpicLevelRangeMaxLevel ||
		!definitionCharacterJobValid(character) || clearedAt.IsZero() {
		return AutoCompleteMainPlan{}, ErrCouponClearLevelInvalid
	}
	plan := AutoCompleteMainPlan{Record: dnfrepo.CloneQuest(record)}
	if plan.Record.States == nil {
		plan.Record.States = map[int64]dnfrepo.QuestState{}
	}
	completed, active, damaged := c.storySweepEvidence(plan.Record)
	plan.DamagedQuestionIDs = damaged
	parents := make(map[int64]struct{})
	for _, definition := range c.ordered {
		if !epicLevelRangeClearable(definition, character, levelMin, levelMax) {
			continue
		}
		state, field, known := mutableQuestState(&plan.Record, definition.ID)
		if known && isCompletedQuestStatus(state.Status) {
			continue
		}
		if !known {
			field = dnfrepo.QuestFieldStates
		}
		state = couponMainQuestClearState(state, definition, levelMax, clearedAt)
		state.Extra["auto_complete_reason"] = "epic_level_range_coupon_no_reward"
		state.Extra["auto_complete_level_min"] = strconv.Itoa(levelMin)
		state.Extra["auto_complete_level_max"] = strconv.Itoa(levelMax)
		switch field {
		case dnfrepo.QuestFieldStates:
			plan.Record.States[definition.ID] = state
		case dnfrepo.QuestFieldProgress:
			plan.Record.Progress[definition.ID] = state
		}
		plan.ChangedFields = mergeQuestChangedField(plan.ChangedFields, field)
		plan.ChangedQuestIDs = append(plan.ChangedQuestIDs, definition.ID)
		plan.EligibleQuestIDs = append(plan.EligibleQuestIDs, definition.ID)
		if definition.ID > plan.HighestCompletedQuest {
			plan.HighestCompletedQuest = definition.ID
		}
		completed[definition.ID] = struct{}{}
		delete(active, definition.ID)
		parents[definition.ID] = struct{}{}
	}
	maxSubID := c.applyMainQuestSweepSubClosure(&plan, parents, levelMax, clearedAt,
		func(definition Definition) bool {
			return definition.LevelMin >= levelMin && definition.LevelMin <= levelMax &&
				!definition.IsEvent && !definition.DisableQuestClear &&
				definitionMatchesCharacter(definition, character)
		})
	if plan.HighestCompletedQuest == 0 && maxSubID > 0 {
		plan.HighestCompletedQuest = maxSubID
	}
	if len(plan.ChangedFields) > 0 {
		plan.Record.UpdatedAt = clearedAt
	}
	return plan, nil
}
