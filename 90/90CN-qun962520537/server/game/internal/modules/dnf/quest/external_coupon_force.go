package quest

import (
	"context"
	"encoding/binary"
	"errors"
	"strconv"
	"strings"
	"time"

	repo "longheng.io/server/internal/modules/dnf/repository"
)

// ErrForceExternalQuestClearUnavailable 表示 GM 强制完成外传任务请求不可执行
// （角色不存在/等级不合法/职业数据异常等）。
var ErrForceExternalQuestClearUnavailable = errors.New("force external quest clear is unavailable")

// ErrForceExternalQuestClearConsume 表示"强制完成并扣券"的扣券前置条件不满足
// （槽位为空、物品不匹配、数量不足）。调用方应在任何任务写入前就失败。
var ErrForceExternalQuestClearConsume = errors.New("force external quest clear consume item is unavailable")

// ExternalCouponConsume 指定"强制完成时顺手消耗哪一张外传券"。
// 槽位和物品 ID 由上层（dnfbridge，持有 PVF 物品目录）解析后传入，quest 包
// 只负责在同一结算事务里校验并扣减，保证"完成任务/扣道具"原子。
type ExternalCouponConsume struct {
	Slot   int16
	ItemID int64
}

// ForceExternalQuestClearInput 是 GM 后台"强制完成外传任务"的输入。
// 默认等价于玩家成功使用一张「外传任务完成券」但不接消耗实物道具；
// Consume 非空时，完成的同时在同一事务里从指定背包槽位扣 1 张该券，
// 与客户端 op515 成功路径保持一致（任务完成与扣券原子、幂等）。
type ForceExternalQuestClearInput struct {
	CharacterID string
	// CutoffLevel 留 0 时按 min(角色等级, 90)；显式传入时再按角色等级/90 收敛。
	CutoffLevel int
	// Consume 为 nil 表示"GM 兜底不扣券"；非 nil 时完成成功才扣 1 张。
	Consume *ExternalCouponConsume
	// Mode 是 GM 强制完成口径："strict"（默认，券同口径）或 "force_all"
	// （所有未完成 [side] 外传任务，跳过等级/前置/Question，保留活动与
	// [disable quest clear] 保护）。
	Mode string
	// IncludeBlocked=true 使用更宽口径（连 Question/选奖/特殊条件的 [side]
	// 也清，且不检查前置），仅 GM 兜底使用，有跳任务条件的风险。
	IncludeBlocked bool
	Now            time.Time
}

// ForceExternalQuestClearResult 是强制完成的结果。
type ForceExternalQuestClearResult struct {
	CharacterID             string
	Level                   int
	CutoffLevel             int
	CompletedQuestIDs       []int64
	BlockedQuestionIDs      []int64
	RemainingExternalQuests int
	RemainingQuestIDs       []int64
	Changed                 bool
	Consumed                bool
	ConsumedItemID          int64
	ConsumedSlot            int16
	ConsumedCountBefore     int64
	ConsumedCountAfter      int64
	Mode                    string
	SkippedProtectedIDs     []int64
	ExcludedSlotUnlockIDs   []int64
	AboveLevelRemaining     int
}

// ForceExternalQuestClear 在角色结算事务内执行与「外传任务完成券」完全相同的
// 外传任务批量完成 planner（PlanCouponExternalQuestClear），不发奖励。
// 当 input.Consume 非空且确有任务完成时，在同一事务里从背包扣 1 张券
// （数量减到 0 则清槽），否则不扣。
func (o *Owner) ForceExternalQuestClear(ctx context.Context, catalog *Catalog, input ForceExternalQuestClearInput) (ForceExternalQuestClearResult, error) {
	if o == nil || o.repositories.CharacterSettlement == nil || catalog == nil || input.CharacterID == "" || input.Now.IsZero() {
		return ForceExternalQuestClearResult{}, ErrForceExternalQuestClearUnavailable
	}
	if input.Consume != nil && (input.Consume.ItemID <= 0 || input.Consume.Slot < 0) {
		return ForceExternalQuestClearResult{}, ErrForceExternalQuestClearConsume
	}

	var result ForceExternalQuestClearResult
	err := o.repositories.CharacterSettlement.WithinCharacterSettlement(ctx, input.CharacterID, func(tx repo.Group) error {
		if tx.Character == nil || tx.Quest == nil {
			return ErrForceExternalQuestClearUnavailable
		}
		c, found, err := tx.Character.Load(ctx, input.CharacterID)
		if err != nil {
			return err
		}
		if !found || c.CharacterID != input.CharacterID {
			return ErrCharacterNotFound
		}
		job, err := strconv.Atoi(c.Job)
		if err != nil {
			return ErrQuestNotAcceptable
		}
		grow, valid := repo.CharacterGrowTypeInDomain(c)
		if !valid {
			return ErrQuestNotAcceptable
		}
		eligibility := CharacterEligibility{Level: c.Level, Job: job, GrowType: grow}
		if !definitionCharacterJobValid(eligibility) {
			return ErrQuestNotAcceptable
		}
		cutoff := input.CutoffLevel
		if cutoff <= 0 {
			cutoff = min(c.Level, CouponExternalQuestClearMaxLevel)
		} else {
			cutoff = min(cutoff, c.Level, CouponExternalQuestClearMaxLevel)
		}
		if cutoff <= 0 {
			return ErrCouponClearLevelInvalid
		}
		quests, found, err := tx.Quest.Load(ctx, input.CharacterID)
		if err != nil {
			return err
		}
		if !found {
			quests = repo.QuestRecord{CharacterID: input.CharacterID}
		} else if quests.CharacterID != input.CharacterID {
			return ErrQuestPersistVerify
		}
		var plan AutoCompleteMainPlan
		switch normalizeForceMode(input.Mode) {
		case "force_all":
			forced, forceErr := catalog.PlanCouponForceAllExternalQuests(quests, eligibility, cutoff, input.Now)
			if forceErr != nil {
				return forceErr
			}
			plan = AutoCompleteMainPlan{
				Record:          forced.Record,
				ChangedQuestIDs: forced.ForcedQuestIDs,
				ChangedFields:   forced.ChangedFields,
			}
			result.Mode = "force_all"
			result.SkippedProtectedIDs = append([]int64(nil), forced.SkippedProtectedIDs...)
			result.ExcludedSlotUnlockIDs = append([]int64(nil), forced.ExcludedSlotUnlockIDs...)
			result.AboveLevelRemaining = forced.AboveLevelRemaining
		default:
			if input.IncludeBlocked {
				plan, err = catalog.PlanCouponExternalQuestClearIncludingBlocked(quests, eligibility, cutoff, input.Now)
			} else {
				plan, err = catalog.PlanCouponExternalQuestClear(quests, eligibility, cutoff, input.Now)
			}
			if err != nil {
				return err
			}
			result.Mode = normalizeForceMode(input.Mode)
		}
		if err != nil {
			return err
		}
		mode := result.Mode
		skipped := result.SkippedProtectedIDs
		excluded := result.ExcludedSlotUnlockIDs
		aboveLevel := result.AboveLevelRemaining
		result = ForceExternalQuestClearResult{
			CharacterID:           input.CharacterID,
			Level:                 c.Level,
			CutoffLevel:           cutoff,
			CompletedQuestIDs:     append([]int64(nil), plan.ChangedQuestIDs...),
			BlockedQuestionIDs:    append([]int64(nil), plan.BlockedQuestionIDs...),
			Changed:               len(plan.ChangedFields) > 0,
			Mode:                  mode,
			SkippedProtectedIDs:   skipped,
			ExcludedSlotUnlockIDs: excluded,
			AboveLevelRemaining:   aboveLevel,
		}
		// 剩余外传任务 = cutoff 以内、该角色可参与、但完成后仍未 completed 的
		// [grade] [side] 任务（含因 Question/选奖/前置未满足而留给正常结算的）。
		completed := make(map[int64]struct{}, len(plan.Record.States)+len(plan.Record.Progress))
		collect := func(states map[int64]repo.QuestState) {
			for id, state := range states {
				if isCompletedQuestStatus(state.Status) {
					completed[id] = struct{}{}
				}
			}
		}
		collect(plan.Record.States)
		collect(plan.Record.Progress)
		for _, definition := range catalog.ordered {
			if normalizeQuestTag(definition.Grade) != "side" {
				continue
			}
			if definition.LevelMin <= 0 || definition.LevelMin > cutoff {
				continue
			}
			if definition.IsEvent || definition.DisableQuestClear || definition.JobChangeQuest != 0 {
				continue
			}
			if !definitionMatchesCharacter(definition, eligibility) {
				continue
			}
			if _, done := completed[definition.ID]; done {
				continue
			}
			result.RemainingQuestIDs = append(result.RemainingQuestIDs, definition.ID)
		}
		result.RemainingExternalQuests = len(result.RemainingQuestIDs)
		if len(plan.ChangedFields) == 0 {
			// 没有可完成的任务 = 不扣券（不能白吃）。
			return nil
		}
		plan.Record.UpdatedAt = input.Now
		if err := repo.SaveQuestFields(ctx, tx.Quest, plan.Record, plan.ChangedFields...); err != nil {
			return err
		}
		if input.Consume == nil {
			return nil
		}
		// 「完成任务 + 扣 1 张券」同一结算事务：任何一步失败整体回滚。
		if tx.Inventory == nil {
			return ErrForceExternalQuestClearConsume
		}
		inv, found, err := tx.Inventory.Load(ctx, input.CharacterID)
		if err != nil {
			return err
		}
		if !found || inv.CharacterID != input.CharacterID {
			return ErrForceExternalQuestClearConsume
		}
		key := "0:" + strconv.Itoa(int(input.Consume.Slot))
		stack, found := inv.Slots[key]
		if !found || stack.ItemID != input.Consume.ItemID || stack.Count <= 0 {
			return ErrForceExternalQuestClearConsume
		}
		inv = repo.CloneInventory(inv)
		stack.Count--
		if stack.Count == 0 {
			delete(inv.Slots, key)
		} else {
			// 客户端投影按 Count 重建数量，RawEntry 里的旧数量不能残留。
			if len(stack.RawEntry) >= 10 {
				binary.LittleEndian.PutUint32(stack.RawEntry[6:10], uint32(stack.Count))
			}
			if stack.Extra != nil {
				stack.Extra["count"] = strconv.FormatInt(stack.Count, 10)
			}
			inv.Slots[key] = stack
		}
		inv.UpdatedAt = input.Now
		if err := repo.SaveInventoryFields(ctx, tx.Inventory, inv, repo.InventoryFieldSlots); err != nil {
			return err
		}
		result.Consumed = true
		result.ConsumedItemID = stack.ItemID
		result.ConsumedSlot = input.Consume.Slot
		result.ConsumedCountBefore = stack.Count + 1
		result.ConsumedCountAfter = stack.Count
		return nil
	})
	if err != nil {
		return ForceExternalQuestClearResult{}, err
	}
	return result, nil
}

// ForceAllExternalQuestExcludedIDs 是 force_all 模式下**保留给玩家自己完成**的
// 开槽任务链（用户明确要求：辅助装备/魔法石/耳环开槽任务不强制清除，其他外传
// 任务才强清）。显式清单便于以后调整；PVF 证据：
//   - 辅助装备：674(1/2) -> 649(2/2) -> 676(穿戴辅助装备)
//   - 魔法石：  675(1/2) -> 650(2/2) -> 677(佩戴魔法石)
//   - 耳环：    2635(1/2) -> 2636(2/2) -> 2711(穿戴耳环)
var ForceAllExternalQuestExcludedIDs = map[int64]string{
	674:  "辅助装备开槽-穿戴辅助装备的资格(1/2)",
	649:  "辅助装备开槽-穿戴辅助装备的资格(2/2)",
	676:  "辅助装备开槽-穿戴辅助装备",
	675:  "魔法石开槽-佩戴魔法石的资格(1/2)",
	650:  "魔法石开槽-佩戴魔法石的资格(2/2)",
	677:  "魔法石开槽-佩戴魔法石",
	2635: "耳环开槽-穿戴耳环(1/2)",
	2636: "耳环开槽-穿戴耳环(2/2)",
	2711: "耳环开槽-穿戴耳环",
}

// ForceAllExternalQuestPlan 是"force_all"模式的规划结果。
type ForceAllExternalQuestPlan struct {
	Record                repo.QuestRecord
	ForcedQuestIDs        []int64
	SkippedProtectedIDs   []int64
	ExcludedSlotUnlockIDs []int64
	AboveLevelRemaining   int
	ChangedFields         []repo.QuestField
	BlockedQuestionIDs    []int64
}

// PlanCouponForceAllExternalQuests 是 GM 后台 force_all 口径：
// 把角色所有未完成的 [side] 外传任务（不限等级、不检查前置、包含 Question/
// 选奖/特殊条件）直接标记 completed；只保留活动任务与 [disable quest clear]
// 保护；不写奖励（reward_state=granted）。用于"任务手册里还剩一大堆外传清不掉"
// 时的强制兜底，使用者需自行承担跳过任务条件的风险。
func (c *Catalog) PlanCouponForceAllExternalQuests(
	record repo.QuestRecord,
	character CharacterEligibility,
	cutoffLevel int,
	clearedAt time.Time,
) (ForceAllExternalQuestPlan, error) {
	if c == nil {
		return ForceAllExternalQuestPlan{}, ErrCatalogEmpty
	}
	if cutoffLevel <= 0 || cutoffLevel > character.Level || cutoffLevel > CouponExternalQuestClearMaxLevel ||
		!definitionCharacterJobValid(character) || clearedAt.IsZero() {
		return ForceAllExternalQuestPlan{}, ErrCouponClearLevelInvalid
	}
	plan := ForceAllExternalQuestPlan{Record: repo.CloneQuest(record)}
	if plan.Record.States == nil {
		plan.Record.States = map[int64]repo.QuestState{}
	}
	for _, definition := range c.ordered {
		if normalizeQuestTag(definition.Grade) != "side" {
			continue
		}
		if _, excluded := ForceAllExternalQuestExcludedIDs[definition.ID]; excluded {
			plan.ExcludedSlotUnlockIDs = append(plan.ExcludedSlotUnlockIDs, definition.ID)
			continue
		}
		if definition.IsEvent || definition.DisableQuestClear || definition.JobChangeQuest != 0 {
			plan.SkippedProtectedIDs = append(plan.SkippedProtectedIDs, definition.ID)
			continue
		}
		if definition.LevelMin <= 0 || definition.LevelMin > cutoffLevel {
			if definition.LevelMin > cutoffLevel {
				plan.AboveLevelRemaining++
			}
			continue
		}
		if !definitionMatchesCharacter(definition, character) {
			continue
		}
		state, field, known := mutableQuestState(&plan.Record, definition.ID)
		if known && isCompletedQuestStatus(state.Status) {
			continue
		}
		if !known {
			field = repo.QuestFieldStates
		}
		state = couponMainQuestClearState(state, definition, definition.LevelMin, clearedAt)
		state.Extra["auto_complete_reason"] = "external_story_force_all_no_reward"
		state.Extra["auto_complete_coupon_scope"] = "external_story_force_all"
		switch field {
		case repo.QuestFieldStates:
			plan.Record.States[definition.ID] = state
		case repo.QuestFieldProgress:
			plan.Record.Progress[definition.ID] = state
		}
		plan.ChangedFields = mergeQuestChangedField(plan.ChangedFields, field)
		plan.ForcedQuestIDs = append(plan.ForcedQuestIDs, definition.ID)
	}
	if len(plan.ChangedFields) > 0 {
		plan.Record.UpdatedAt = clearedAt
	}
	return plan, nil
}

// normalizeForceMode 把 GM 传入的口径收敛到 strict / force_all。
func normalizeForceMode(mode string) string {
	if strings.EqualFold(strings.TrimSpace(mode), "force_all") {
		return "force_all"
	}
	return "strict"
}
