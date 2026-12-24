package main

import (
	"context"
	"fmt"
	"time"

	"dfolan/internal/catalog"
	"dfolan/internal/crystal"
	"dfolan/internal/database"
)

// 终局副本进本次数：判定 → 占用 → 再判疲劳/扣门票。
//
// 顺序是**先判次数、再判疲劳**，理由有两条：
//  1. 次数不足必须最早被拒，玩家看到的原因才准确；
//  2. 判定本身只读（checkDungeonEntryLimit 不写任何计数），所以「次数不足被拒」
//     不可能白扣一次疲劳。
//
// 真正的计数占用放在所有准入检查通过之后（claimDungeonEntry），日/周两档由
// database.Store 在**同一事务**里一起扣，避免「日限扣了、周限没扣」的半截状态。
//
// 次数不是 PVF 字段：DungeonDefinition 原本没有次数字段、源里的 `[clear count]`
// 也不会被解析，所以上限由 configs/dungeon_unlocks.json 的 entry_limits 在加载期
// 注入 Definition.DailyLimit/WeeklyLimit；这里只读 Definition，不回头查配置。

// dungeonEntryPeriods 把 Definition 的两档上限翻译成要占用的周期额度。
// 未配置次数（两档都是 0）返回 nil，调用方据此跳过全部读写。
func dungeonEntryPeriods(def catalog.DungeonDefinition, now time.Time) []database.DungeonEntryPeriod {
	if def.ID == 0 || (def.DailyLimit == 0 && def.WeeklyLimit == 0) {
		return nil
	}
	periods := make([]database.DungeonEntryPeriod, 0, 2)
	if def.DailyLimit > 0 {
		periods = append(periods, database.DungeonEntryPeriod{
			Type:  database.DungeonEntryPeriodDaily,
			Key:   crystal.DayKey(now),
			Limit: def.DailyLimit,
		})
	}
	if def.WeeklyLimit > 0 {
		periods = append(periods, database.DungeonEntryPeriod{
			Type:  database.DungeonEntryPeriodWeekly,
			Key:   crystal.WeekKey(now),
			Limit: def.WeeklyLimit,
		})
	}
	return periods
}

func dungeonEntryLimitOf(periods []database.DungeonEntryPeriod, periodType int) uint32 {
	for _, period := range periods {
		if period.Type == periodType {
			return period.Limit
		}
	}
	return 0
}

// dungeonEntryDenied 把拒绝原因包装成一句话；%w 保证调用方仍能 errors.Is 判定。
func dungeonEntryDenied(dungeonID uint32, periodType int, used int64, limit uint32) error {
	label := "今日"
	if periodType == database.DungeonEntryPeriodWeekly {
		label = "本周"
	}
	return fmt.Errorf("%w：副本 %d %s已进入 %d/%d 次", database.ErrDungeonEntryLimit, dungeonID, label, used, limit)
}

// checkDungeonEntryLimit 是**只读**准入判定，必须在疲劳准入之前调用。
func (w *worldSession) checkDungeonEntryLimit(ctx context.Context, def catalog.DungeonDefinition) error {
	periods := dungeonEntryPeriods(def, time.Now())
	if len(periods) == 0 || w.store == nil {
		return nil
	}
	for _, period := range periods {
		used, err := w.store.DungeonEntriesUsed(ctx, w.role.ID, def.ID, period.Type, period.Key)
		if err != nil {
			return fmt.Errorf("read dungeon entry count: %w", err)
		}
		if used >= int64(period.Limit) {
			return dungeonEntryDenied(def.ID, period.Type, used, period.Limit)
		}
	}
	return nil
}

// claimDungeonEntry 在全部准入检查通过后原子占用日/周额度。
// 未命中说明并发抢额度输了，按次数不足处理并让本次进入失败（不扣疲劳/门票）。
func (w *worldSession) claimDungeonEntry(ctx context.Context, def catalog.DungeonDefinition) error {
	periods := dungeonEntryPeriods(def, time.Now())
	if len(periods) == 0 || w.store == nil {
		return nil
	}
	claim, err := w.store.ClaimDungeonEntry(ctx, w.role.ID, def.ID, periods)
	if err != nil {
		return fmt.Errorf("claim dungeon entry count: %w", err)
	}
	if claim.OK {
		return nil
	}
	return dungeonEntryDenied(def.ID, claim.MissType, claim.MissUsed, dungeonEntryLimitOf(periods, claim.MissType))
}
