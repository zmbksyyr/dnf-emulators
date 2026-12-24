package quest

import (
	"context"
	"dfolan/internal/character"
	"dfolan/internal/savecontract"
	"encoding/json"
	"fmt"
	"sort"
)

// BoostStorySkipPlan 是 662 直升胶囊落地后的清除判据，两类任务共用同一条
// `0 < 最低等级 <= goal` 上界（goal 取活动自身的 `[goal level]`，**含等于**：115 级当前章
// 主线（源里 min=115 的 epic 共 60 条）也是直升角色该一次清掉的，业主 2026-10-06
// 实机反馈「还剩 115 级的任务」即角色 1 库里剩下的 22841/23028（`[epic]` min=115）。
// 这与 2026-10-05 奥德赛毕业那次「删掉 min>=115 过滤」的裁决同一口径）：
//
//  1. 主线：源里 `[grade] [epic]`（客户端任务手册里的 Act 章节线）。
//  2. 觉醒链：源里 `[grade] [episode]` 且带 `[job change quest]` 的那批，即
//     `contents/2024/awakeningquestrenewal/quest/act_awakening/` 下 2nd_Awakening
//     （min=75、`[job change quest] 3`）与 Real_Awakening（min=100、`[job change quest] 4`）
//     各分支 4 步链，共 552 条。胶囊在 `character.BoostLevel` 里把觉醒一路顶到阶段 3，
//     这两条链发的那部分已经白给，任务却因 `[target character]` 的觉醒阶段列了 2/3
//     而继续匹配 115 级角色 —— 业主 2026-10-26 实机反馈「直升到 115 以后，任务栏还会出现
//     100 级的真正的觉醒任务」就是这条（同一屏的「觉醒 - 天境之人 (1/4)」是它的 75 级姊妹链）。
//     `[episode]` 另有 56 条不带 `[job change quest]` 的剧情场景任务（均衡仲裁者、风暴航路、
//     智慧的引导、红玉的诅咒、终末崇拜者…），115 级本来就该继续可接，**不**跟着清。
//
// 与奥德赛毕业共用 epic 扫源判据，但**不**读 `aradodyssey.etc [quest clear]` 那张表：
// 那是奥德赛课的源，普通角色没有对应字段（662 的 `boostup.evt` 只声明
// `[quest clear item]` 三张 `[side]` 墙清券，见
// docs/protocol/boostup662-story-skip-20261006.md），所以这里按业主裁决取服侧策略。
func (s *Service) BoostStorySkipPlan(role character.Character, goal byte) ([]uint16, error) {
	if goal == 0 || len(s.Catalog.Quests) == 0 ||
		role.ConfigVersion != savecontract.Identity() || role.ConfigVersion != s.Catalog.Source.SaveIdentity() || role.ConfigVersion != s.Professions.Source.SaveIdentity() {
		return nil, fmt.Errorf("boost skip catalogs are missing or mismatched")
	}
	var state character.State
	if e := json.Unmarshal(role.State, &state); e != nil {
		return nil, e
	}
	if state.Level < goal {
		return nil, fmt.Errorf("boost skip requires the event goal level")
	}
	profession, ok := s.Professions.Professions[role.Profession]
	if !ok {
		return nil, fmt.Errorf("boost skip profession absent from source")
	}
	ids := make([]uint16, 0, 64)
	for id, q := range s.Catalog.Quests {
		grade := cells(q.Script.Cells, "[grade]")
		if len(grade) != 1 || grade[0].Type != 6 || q.MinimumLevel == 0 || q.MinimumLevel > uint32(goal) {
			continue
		}
		mainline := grade[0].Text == "[epic]"
		awakening := grade[0].Text == awakeningGrade && len(cells(q.Script.Cells, "[job change quest]")) > 0
		if !mainline && !awakening {
			continue
		}
		allowed := jobAllowed(q.Jobs, profession.Job)
		for _, grow := range cells(q.Script.Cells, "[grow type]") {
			if grow.Type != 0 {
				return nil, fmt.Errorf("boost skip quest %d grow type unresolved", id)
			}
			if grow.Value >= 0 && grow.Value != int32(state.Advancement) {
				allowed = false
			}
		}
		// 觉醒链按 `[target character]` 的（职业、转职分支、觉醒阶段）三元组选，
		// 与可接清单 available() 用的是同一个谓词：只清这个角色本来就会被继续
		// 提供的那条分支链，别分支的 546 条不写进他的完成位图。epic 主线沿用
		// v2 的判据不动（源里 97 条 epic 带 `[target character]`，收紧会改主线口径）。
		if awakening {
			targets, parsed := targetCharacters(q.Script.Cells)
			if !parsed {
				return nil, fmt.Errorf("boost skip quest %d target character unresolved", id)
			}
			allowed = allowed && targetCharacterAllowed(targets, profession.Job, state.Advancement, state.Awakening)
		}
		if allowed {
			ids = append(ids, uint16(id))
		}
	}
	sort.Slice(ids, func(i, j int) bool { return ids[i] < ids[j] })
	return ids, nil
}

// awakeningGrade 是觉醒链在源里的 `[grade]` 令牌（客户端任务手册把它染成「事件」）。
// 单靠它圈不住范围：`[episode]` 608 条里只有 552 条带 `[job change quest]`，
// 剩下 56 条是 115 级仍应可接的剧情场景任务，完整判据见 BoostStorySkipPlan。
const awakeningGrade = "[episode]"

// BoostStorySkip 幂等：character_events 的 boost-story-skip-v3 行就是标记；
// 只持有 v1/v2 收据的角色（v1 漏了 min=goal 那批 epic，v2 漏了整批觉醒链）在这里补一次，
// 见 database.CommitBoostStorySkip。
func (s *Service) BoostStorySkip(ctx context.Context, role character.Character, goal byte) (int, bool, error) {
	if s.Store == nil || goal == 0 || role.ID == 0 {
		return 0, false, fmt.Errorf("boost skip store/role missing")
	}
	return s.Store.CommitBoostStorySkip(ctx, role.AccountID, role.ID, savecontract.Identity(),
		func(current character.Character) ([]uint16, error) { return s.BoostStorySkipPlan(current, goal) })
}
