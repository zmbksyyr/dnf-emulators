package quest

import (
	"context"
	"encoding/binary"
	"fmt"
	"math"
	"strconv"
	"time"

	"longheng.io/server/internal/modules/dnf/jobmap"
	"longheng.io/server/internal/modules/dnf/profession"
	repo "longheng.io/server/internal/modules/dnf/repository"
	skill "longheng.io/server/internal/modules/dnf/skill"
)

const (
	CouponMainStory       = "main_story"
	CouponFirstAwakening  = "first_awakening"
	CouponSecondAwakening = "second_awakening"
	CouponNamedQuests     = "named_quests"
	CouponAchievement     = "achievement"
	CouponSideQuests      = "side_quests"
	CouponSingleQuest     = "single_quest"
	// CouponEpicLevelRange 是"按任务等级区间清 epic 任务"的券（PVF
	// `[action type] [quest clear]` + `[minimum level]`/`[maximum level]`，
	// 现用客户端物品是 10006038「任务完成券(Lv1~50)」）。它把 `[level]` 下限
	// 落在券声明区间内的 epic 任务全部写 completed，不沿前置链做固定点推进。
	CouponEpicLevelRange = "epic_level_range"
	// CouponExternalStory 是"外传任务完成券"（PVF `[action type] [quest clear]`
	// 或 `[side quest clear]`，`[name]` 含「外传」）。券面语义是「使用后，可以
	// 自动完成当前Lv为止的所有外传任务」：按真实前置固定点把 `[grade] [side]`
	// 任务批量写 completed（含未接取的前置链），不发任何奖励。
	//
	// 它与 CouponMainStory 严格分流：外传券不清主线（`[epic]`），主线券不清
	// 外传（`[side]`）。真档物品例：10157196 / 10162220 / 490003166 /
	// 490003186 / 490003755 / 490004007 / 490006071。
	CouponExternalStory = "external_story"
)

// ClearCoupon is resolved from the actual inventory item's PVF, never from a
// client-supplied task ID, level or profession.
type ClearCoupon struct {
	ItemID           int64
	Kind             string
	MinimumLevel     int
	MaximumLevel     int
	CutoffLevel      int
	Jobs             []int
	ExcludedJobs     []int
	ExcludedBranches [][2]int
	DisallowHardcore bool
	Places           []string
	QuestIDs         []int64
	// QuestLevelMin/QuestLevelMax 是"按任务等级区间清任务"券要清除的任务
	// `[level]` 下限区间（含两端）。只有 CouponEpicLevelRange 使用；来源是券
	// 自己的 PVF `[minimum level]`/`[maximum level]`，不是客户端上报值。
	QuestLevelMin int
	QuestLevelMax int
	// CoversExternalSelfAwakening 表示这张觉醒完成券在券面允许外传职业的
	// “自觉/自我觉醒”任务。判据只看 PVF `[action type]` 的第二个整数是否为 1
	// （存档 490008306 `[first awaken clear] 1 1`、490008307
	// `[second awaken clear] 0 1`、10157835/10157836、10303236 等含外传自觉的
	// 券；10162928/10162929/10164042/10164650 只有第一个参数）。
	//
	// 外传职业（job 9 黑暗武士 / 10 缔造者）没有转职分支，grow 低四位为 0，
	// 它们的一次/二次觉醒走 realization 任务「自我觉醒」；没有这个标志时
	// 觉醒券必须保持原来的拒绝行为。
	CoversExternalSelfAwakening bool
}

type UseClearCouponInput struct {
	AccountID, CharacterID string
	Slot                   int16
	Coupon                 ClearCoupon
	Now                    time.Time
	Profiles               *profession.Profiles
	Skills                 *skill.Table
	AllocateItem           FinishItemAllocator
	NormalizeSource        func(repo.ItemStack) (repo.ItemStack, error)
	// ValidateSource runs under the settlement lock, before any mutation.
	ValidateSource func(repo.CharacterRecord, repo.ItemStack) error
}

type UseClearCouponResult struct {
	BlockedQuestionIDs []int64
	DamagedQuestionIDs []int64
	Character          repo.CharacterRecord
	Skill              repo.SkillRecord
	Quests             repo.QuestRecord
	ChangedQuestIDs    []int64
	Remaining          int64
	CutoffLevel        int
	Changed            bool
	Awakened           bool
	SlotsExpanded      bool
	Items              []FinishCommittedItem
}

// UseClearCoupon revalidates ownership, source and eligibility under the same
// lock that commits quest completion, awakening skills and consumption.
func (o *Owner) UseClearCoupon(ctx context.Context, catalog *Catalog, input UseClearCouponInput) (UseClearCouponResult, error) {
	if o == nil || o.repositories.CharacterSettlement == nil || catalog == nil || input.AccountID == "" || input.CharacterID == "" || input.Slot < 0 || input.Coupon.ItemID <= 0 || input.Now.IsZero() {
		return UseClearCouponResult{}, ErrCouponClearUnavailable
	}
	if input.Coupon.Kind != CouponMainStory && input.Coupon.Kind != CouponFirstAwakening && input.Coupon.Kind != CouponSecondAwakening && input.Coupon.Kind != CouponNamedQuests && input.Coupon.Kind != CouponAchievement && input.Coupon.Kind != CouponSideQuests && input.Coupon.Kind != CouponEpicLevelRange && input.Coupon.Kind != CouponExternalStory {
		return UseClearCouponResult{}, ErrCouponClearUnavailable
	}
	var result UseClearCouponResult
	err := o.repositories.CharacterSettlement.WithinCharacterSettlement(ctx, input.CharacterID, func(tx repo.Group) error {
		if tx.Character == nil || tx.Inventory == nil || tx.Quest == nil {
			return ErrCouponClearUnavailable
		}
		c, found, err := tx.Character.Load(ctx, input.CharacterID)
		if err != nil {
			return err
		}
		if !found || c.CharacterID != input.CharacterID || c.AccountID != input.AccountID {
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
		if !definitionCharacterJobValid(eligibility) || c.Level < input.Coupon.MinimumLevel || (input.Coupon.MaximumLevel > 0 && c.Level > input.Coupon.MaximumLevel) {
			return ErrCouponClearLevelInvalid
		}
		if len(input.Coupon.Jobs) > 0 {
			allowed := false
			for _, j := range input.Coupon.Jobs {
				allowed = allowed || j == job
			}
			if !allowed {
				return ErrQuestNotAcceptable
			}
		}
		{
			if c.Stats["delete_flag"] != 0 || input.Coupon.DisallowHardcore && c.Stats["is_hardcore_mode"] != 0 {
				return ErrQuestNotAcceptable
			}
			for _, excluded := range input.Coupon.ExcludedJobs {
				if job == excluded {
					return ErrQuestNotAcceptable
				}
			}
			for _, excluded := range input.Coupon.ExcludedBranches {
				if job == excluded[0] && grow&15 == excluded[1] {
					return ErrQuestNotAcceptable
				}
			}
		}
		inv, found, err := tx.Inventory.Load(ctx, input.CharacterID)
		if err != nil {
			return err
		}
		if !found || inv.CharacterID != input.CharacterID {
			return ErrCouponClearUnavailable
		}
		key := "0:" + strconv.Itoa(int(input.Slot))
		stack, found := inv.Slots[key]
		if !found || stack.ItemID != input.Coupon.ItemID || stack.Count <= 0 || stack.Count > math.MaxInt32 {
			return ErrCouponClearUnavailable
		}
		if input.NormalizeSource != nil {
			stack, err = input.NormalizeSource(stack)
			if err != nil {
				return err
			}
			inv = repo.CloneInventory(inv)
			inv.Slots[key] = stack
		}
		if !stack.ExpireAt.IsZero() && !input.Now.Before(stack.ExpireAt) {
			return ErrCouponClearUnavailable
		}
		if input.ValidateSource != nil {
			if err := input.ValidateSource(c, stack); err != nil {
				return err
			}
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
		result = UseClearCouponResult{Character: repo.CloneCharacter(c), Quests: repo.CloneQuest(quests), Remaining: stack.Count}
		var fields []repo.QuestField
		if input.Coupon.Kind == CouponMainStory {
			cutoff := min(c.Level, CouponMainQuestClearMaxLevel)
			if input.Coupon.CutoffLevel > 0 {
				cutoff = min(cutoff, input.Coupon.CutoffLevel)
			}
			plan, err := catalog.PlanCouponMainQuestClear(quests, eligibility, cutoff, CouponClearScopeMainStorySweep, input.Now)
			if err != nil {
				return err
			}
			result.Quests = plan.Record
			result.BlockedQuestionIDs = append([]int64(nil), plan.BlockedQuestionIDs...)
			result.DamagedQuestionIDs = append([]int64(nil), plan.DamagedQuestionIDs...)
			result.ChangedQuestIDs = append(plan.ChangedQuestIDs, plan.ChangedLinkedSubIDs...)
			result.CutoffLevel = cutoff
			fields = plan.ChangedFields
		} else if input.Coupon.Kind == CouponExternalStory {
			// 外传任务完成券：cutoff = min(角色Lv, 券声明上限, 90)。券面的
			// [maximum level] 已是可用等级门禁（上面已校验 c.Level 不超它），
			// 这里再按券面封顶一次，防止低等级券在高等级角色上清过头。
			cutoff := min(c.Level, CouponExternalQuestClearMaxLevel)
			if input.Coupon.MaximumLevel > 0 {
				cutoff = min(cutoff, input.Coupon.MaximumLevel)
			}
			plan, err := catalog.PlanCouponExternalQuestClear(quests, eligibility, cutoff, input.Now)
			if err != nil {
				return err
			}
			result.Quests = plan.Record
			result.BlockedQuestionIDs = append([]int64(nil), plan.BlockedQuestionIDs...)
			result.DamagedQuestionIDs = append([]int64(nil), plan.DamagedQuestionIDs...)
			result.ChangedQuestIDs = append(plan.ChangedQuestIDs, plan.ChangedLinkedSubIDs...)
			result.CutoffLevel = cutoff
			fields = plan.ChangedFields
		} else if input.Coupon.Kind == CouponEpicLevelRange {
			// 任务完成券(Lv1~50)：按券声明的任务等级区间直接完成 epic 任务，
			// 不要求前置已接取（与主线完成券的固定点推进不同）。
			plan, err := catalog.PlanEpicLevelRangeQuestClear(quests, eligibility,
				input.Coupon.QuestLevelMin, input.Coupon.QuestLevelMax, input.Now)
			if err != nil {
				return err
			}
			result.Quests = plan.Record
			result.BlockedQuestionIDs = append([]int64(nil), plan.BlockedQuestionIDs...)
			result.DamagedQuestionIDs = append([]int64(nil), plan.DamagedQuestionIDs...)
			result.ChangedQuestIDs = append(plan.ChangedQuestIDs, plan.ChangedLinkedSubIDs...)
			result.CutoffLevel = input.Coupon.QuestLevelMax
			fields = plan.ChangedFields
		} else if input.Coupon.Kind == CouponNamedQuests || input.Coupon.Kind == CouponAchievement || input.Coupon.Kind == CouponSideQuests {
			inv = repo.CloneInventory(inv)
			fields, err = catalog.applySelectedCouponQuests(&result, &inv, eligibility, input)
			if err != nil {
				return err
			}
			if result.SlotsExpanded {
				result.Character.UpdatedAt = input.Now
				if err := repo.SaveCharacterFields(ctx, tx.Character, result.Character, repo.CharacterFieldStats); err != nil {
					return err
				}
			}
		} else {
			// Both normal awakening stages use the existing PVF-backed transition.
			// 外传职业（黑暗武士/缔造者）没有转职分支、grow 低四位为 0，觉醒走
			// PVF realization 任务「自我觉醒」；只有券面 `[action type]` 第二个
			// 参数为 1 的“含自觉”觉醒券（490008306/490008307 等）才允许外传职业使用，
			// 写着“外传角色无法使用”的券（10162928/10162929）继续拒绝。
			targetStage, questMarker, minimum := 1, 2, 50
			if input.Coupon.Kind == CouponSecondAwakening {
				targetStage, questMarker, minimum = 2, 3, 75
			}
			external := jobmap.External(job)
			if external {
				if !input.Coupon.CoversExternalSelfAwakening {
					return ErrQuestNotAcceptable
				}
			} else if grow&15 == 0 {
				return ErrQuestNotAcceptable
			}
			if c.Level < minimum {
				return ErrQuestNotAcceptable
			}
			if grow>>4 >= targetStage {
				return nil
			}
			if grow>>4 != targetStage-1 {
				return ErrQuestNotAcceptable
			}
			if input.Profiles == nil || input.Skills == nil || tx.Skill == nil {
				return ErrFinishProfessionUnavailable
			}
			transition, err := input.Profiles.PlanTransition(byte(job), byte(grow), profession.Request{Kind: profession.KindAwakening, ChainType: 2, GrowNumber: byte(targetStage), JobChangeQuest: questMarker})
			if err != nil {
				return err
			}
			terminal := false
			for _, def := range catalog.ordered {
				if def.JobChangeQuest != questMarker || !definitionMatchesCharacter(def, eligibility) || def.LevelMin > c.Level {
					continue
				}
				if normalizeQuestTag(def.RewardType) == "awakening type" && len(def.RewardIntData) > 0 && def.RewardIntData[0] == int64(targetStage) {
					terminal = true
				}
				state, field, known := mutableQuestState(&result.Quests, def.ID)
				// An awakening marker cannot authorize an unanswered player choice.
				if input.Coupon.Kind == CouponSecondAwakening && normalizeQuestTag(def.Type) == "question" &&
					(!known || !isCompletedQuestStatus(state.Status) || !validSecondAwakeningQuestionAnswer(def, state)) {
					return ErrQuestNotAcceptable
				}
				if known && isCompletedQuestStatus(state.Status) {
					continue
				}
				if !known {
					field = repo.QuestFieldStates
				}
				state = couponMainQuestClearState(state, def, c.Level, input.Now)
				state.Extra["auto_complete_reason"] = input.Coupon.Kind + "_coupon_no_reward"
				if field == repo.QuestFieldProgress {
					result.Quests.Progress[def.ID] = state
				} else {
					if result.Quests.States == nil {
						result.Quests.States = make(map[int64]repo.QuestState)
					}
					result.Quests.States[def.ID] = state
				}
				fields = mergeQuestChangedField(fields, field)
				result.ChangedQuestIDs = append(result.ChangedQuestIDs, def.ID)
			}
			if !terminal {
				return fmt.Errorf("%w: awakening stage %d terminal is missing", ErrQuestDefinitionMissing, targetStage)
			}
			skills, found, err := tx.Skill.Load(ctx, input.CharacterID)
			if err != nil {
				return err
			}
			if !found || skills.CharacterID != input.CharacterID || skills.Points.SyncedLevel != c.Level {
				return ErrFinishProfessionUnavailable
			}
			skills, err = input.Profiles.ApplySkillTransition(input.Skills, byte(job), c.Level, transition, skills, skills.Points)
			if err != nil {
				return err
			}
			result.Character.Stats["grow_type"] = int64(transition.NewGrowType)
			result.Character.UpdatedAt = input.Now
			skills.UpdatedAt = input.Now
			result.Skill = skills
			result.Awakened = true
			if err := repo.SaveCharacterFields(ctx, tx.Character, result.Character, repo.CharacterFieldStats); err != nil {
				return err
			}
			if err := repo.SaveSkillFields(ctx, tx.Skill, skills, repo.SkillFieldSkills, repo.SkillFieldLayouts, repo.SkillFieldPoints); err != nil {
				return err
			}
		}
		if len(fields) == 0 && !result.Awakened && !result.SlotsExpanded {
			return nil
		}
		result.Quests.UpdatedAt = input.Now
		if len(fields) > 0 {
			if err := repo.SaveQuestFields(ctx, tx.Quest, result.Quests, fields...); err != nil {
				return err
			}
		}
		inv = repo.CloneInventory(inv)
		stack = inv.Slots[key]
		stack.Count--
		result.Remaining = stack.Count
		if stack.Count == 0 {
			delete(inv.Slots, key)
		} else {
			// The item projector rebuilds counts from Count; stale raw counts must not
			// survive a partial stack consumption.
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
		result.Changed = true
		return nil
	})
	if err != nil {
		return UseClearCouponResult{}, err
	}
	return result, nil
}
