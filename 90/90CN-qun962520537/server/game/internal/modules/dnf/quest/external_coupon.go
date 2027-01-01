package quest

import (
	"time"

	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

// CouponExternalQuestClearMaxLevel 是"外传任务完成券"按角色等级清任务时允许的
// 最高等级。PVF 真档里外传券（`[grade] [side]`）的 `[level]` 下限最高就是 90
// （490003755 / 490004007 等 90 级版本），因此 90 是安全上限，避免越界配置被
// 当成"清全部"。
const CouponExternalQuestClearMaxLevel = 90

// externalQuestClearableBase 是"这条外传任务能不能被外传完成券扫中"的 PVF 定义
// 层判定（不看任务是否已接取、前置是否完成）：
//
//   - `[grade] [side]`：PVF 里外传任务就是 side（真档证据：`[side quest clear]`
//     的 10162220「外传任务完成券」、故事簿/深渊派对外传任务全部声明 `[side]`）；
//     主线（`[epic]`）、支线（`[common unique]`）、成就、活动一行都不造。
//   - `[level]` 下限不高于 cutoff（券面「当前Lv为止」的语义）；
//   - 活动任务、PVF 显式 `[disable quest clear]` 的任务不动；
//   - 职业/成长阶段谓词继续用共享的 definitionMatchesCharacter。
func externalQuestClearableBase(definition Definition, character CharacterEligibility, cutoffLevel int) bool {
	return normalizeQuestTag(definition.Grade) == "side" &&
		definition.LevelMin > 0 && definition.LevelMin <= cutoffLevel &&
		!definition.IsEvent && !definition.DisableQuestClear &&
		!definition.HasCreatureRequirement && !definition.HasExpertRequirement &&
		definitionMatchesCharacter(definition, character)
}

// externalQuestClearable 在定义层判定之上再加"自动完成不会替玩家做选择"的守则：
// Question（必答题）、带选奖（reward selection）的任务必须留给正常结算；转职/
// 活动/宠物等特殊任务同样不碰。storySweepOrdinary 是主线一键完成与升级券共用的
// 同一条守则。
func externalQuestClearable(definition Definition, character CharacterEligibility, cutoffLevel int) bool {
	return externalQuestClearableBase(definition, character, cutoffLevel) &&
		storySweepOrdinary(definition)
}

// externalStoryDependencies 是外传券专用的前置判定：同属 [side] 的前置仍要求
// 完成，主线 [epic] 等非外传前置不阻塞外传任务本身（也不会被写成完成）。
// 这样 2903 这类挂在未完成主线 4872 之后的外传任务，能被外传券直接标记完成。
func (c *Catalog) externalStoryDependencies(definition Definition, record dnfrepo.QuestRecord, completed, active map[int64]struct{}) bool {
	if len(definition.PreRequiredGroups) > 0 {
		groups := make([][]int64, 0, len(definition.PreRequiredGroups))
		for _, group := range definition.PreRequiredGroups {
			sideRequired := make([]int64, 0, len(group))
			for _, id := range group {
				prerequisite, known := c.Find(id)
				if !known || normalizeQuestTag(prerequisite.Grade) != "side" {
					// 未知前置继续按 fail-closed 处理；已知非外传前置不作为门禁。
					if !known {
						sideRequired = append(sideRequired, id)
					}
					continue
				}
				sideRequired = append(sideRequired, id)
			}
			groups = append(groups, sideRequired)
		}
		definition.PreRequiredGroups = groups
	}
	return c.storySweepDependencies(definition, record, completed, active)
}

// PlanCouponExternalQuestClear 规划一次"外传任务完成券"的清任务：把 PVF
// `[grade] [side]`、`[level]` 下限不高于 cutoffLevel 的外传任务写成 completed。
//
// 与主线完成券（PlanCouponMainQuestClear）的共同点：沿同属外传的前置
// （`[pre required quest]` / `[pre required answer]`）与碰撞规则做固定点推进；
// Question、选奖、职业权限留给正常结算；不发放任何任务奖励
// （Extra["reward_state"] = granted，finish 路径不会再结算一次）。
//
// 关键区别：**只扫 `[side]`，绝不写 `[epic]` 主线**。外传任务如果还挂着尚未
// 完成的主线/非外传前置，券仍然直接完成该外传任务，但不会把那一条主线写完成；
// 同属 `[side]` 的前置链仍按固定点顺序推进（例如 2903 → 2904）。
//
// 幂等：已经 completed 的行走一个字节都不改，重复使用同一张券返回空计划。
func (c *Catalog) PlanCouponExternalQuestClear(
	record dnfrepo.QuestRecord,
	character CharacterEligibility,
	cutoffLevel int,
	clearedAt time.Time,
) (AutoCompleteMainPlan, error) {
	return c.planCouponExternalQuestClear(record, character, cutoffLevel, clearedAt, false)
}

// PlanCouponExternalQuestClearIncludingBlocked 是 GM 后台"更宽口径"强制完成：
// 除了普通外传任务，还会清掉 base 口径允许但被 storySweepOrdinary 守则
// （Question/选奖/特殊条件）挡住的 [side] 任务，并跳过前置未完成门禁。
// 仅用于 GM 兜底（includeBlocked=true），有跳过任务条件的风险，默认不启用。
func (c *Catalog) PlanCouponExternalQuestClearIncludingBlocked(
	record dnfrepo.QuestRecord,
	character CharacterEligibility,
	cutoffLevel int,
	clearedAt time.Time,
) (AutoCompleteMainPlan, error) {
	return c.planCouponExternalQuestClear(record, character, cutoffLevel, clearedAt, true)
}

func (c *Catalog) planCouponExternalQuestClear(
	record dnfrepo.QuestRecord,
	character CharacterEligibility,
	cutoffLevel int,
	clearedAt time.Time,
	includeBlocked bool,
) (AutoCompleteMainPlan, error) {
	if c == nil {
		return AutoCompleteMainPlan{}, ErrCatalogEmpty
	}
	if cutoffLevel <= 0 || cutoffLevel > character.Level || cutoffLevel > CouponExternalQuestClearMaxLevel ||
		!definitionCharacterJobValid(character) || clearedAt.IsZero() {
		return AutoCompleteMainPlan{}, ErrCouponClearLevelInvalid
	}
	plan := AutoCompleteMainPlan{Record: dnfrepo.CloneQuest(record)}
	if plan.Record.States == nil {
		plan.Record.States = map[int64]dnfrepo.QuestState{}
	}
	completed, active, damaged := c.storySweepEvidence(plan.Record)
	plan.DamagedQuestionIDs = damaged
	// 固定点推进：每一轮至少要多完成一条，最多 len(c.ordered) 轮。未知任务行
	// 在依赖满足时按 States 字段创建（完成券不要求玩家先接取外传任务）。
	for pass := 0; pass <= len(c.ordered); pass++ {
		changed := false
		for _, definition := range c.ordered {
			clearable := externalQuestClearable
			if includeBlocked {
				clearable = externalQuestClearableBase
			}
			if !clearable(definition, character, cutoffLevel) {
				continue
			}
			state, field, known := mutableQuestState(&plan.Record, definition.ID)
			if known {
				if isCompletedQuestStatus(state.Status) {
					continue
				}
				// 只推进"激活态"的行；已放弃/失败等历史状态不重写。
				if !isActiveQuestStatus(state.Status) {
					continue
				}
			}
			if !includeBlocked && !c.externalStoryDependencies(definition, plan.Record, completed, active) {
				continue
			}
			if !known {
				field = dnfrepo.QuestFieldStates
			}
			state = couponMainQuestClearState(state, definition, cutoffLevel, clearedAt)
			state.Extra["auto_complete_reason"] = "external_story_level_clear_no_reward"
			if includeBlocked {
				state.Extra["auto_complete_coupon_scope"] = "external_story_sweep_include_blocked"
			} else {
				state.Extra["auto_complete_coupon_scope"] = "external_story_sweep"
			}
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
			changed = true
		}
		if !changed {
			break
		}
	}
	// Question 任务是"需要玩家答题"的节点：不能替玩家完成，但要让调用方看到
	// 哪些外传问题被券挡住（与主线 planner 的 BlockedQuestionIDs 同口径）。
	for _, definition := range c.ordered {
		if normalizeQuestTag(definition.Type) != "question" {
			continue
		}
		if !externalQuestClearableBase(definition, character, cutoffLevel) {
			continue
		}
		if state, known := questStateFor(plan.Record, definition.ID); known && isCompletedQuestStatus(state.Status) {
			continue
		}
		if c.externalStoryDependencies(definition, plan.Record, completed, active) {
			plan.BlockedQuestionIDs = append(plan.BlockedQuestionIDs, definition.ID)
		}
	}
	if len(plan.ChangedFields) > 0 {
		plan.Record.UpdatedAt = clearedAt
	}
	return plan, nil
}
