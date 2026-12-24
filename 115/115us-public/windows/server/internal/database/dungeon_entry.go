package database

import (
	"context"
	"errors"
	"fmt"
	"time"
)

// 副本进入次数（character_dungeon_entries，迁移 0048）。
//
// 为什么必须落在服务端：源 PVF 的 `[clear count]` 不会被 DungeonDefinition 解析，
// 所以「无疲劳 + 无门票」的副本在服务端眼里是完全不限次的。次数上限由
// configs/dungeon_unlocks.json 的 entry_limits 给出（加载期注入 Definition），
// 本文件只负责计数：日/周两个档位在**同一个事务**里一起占用，任何一个不够就整体
// 回滚，不会出现「日限扣了、周限没扣」的半截状态。
//
// 并发规则与 account_shop_limits 一致：先 INSERT OR IGNORE 建行，再用
// `used + 1 <= limit` 的条件 UPDATE；RowsAffected==1 才算命中，禁止先 SELECT 再写。

const (
	// DungeonEntryPeriodDaily 对应迁移 0048 的 period_type=1（UTC+8 自然日）。
	DungeonEntryPeriodDaily = 1
	// DungeonEntryPeriodWeekly 对应迁移 0048 的 period_type=2（UTC+8 自然周，周一为界）。
	DungeonEntryPeriodWeekly = 2
)

// DungeonEntryPeriod 是一次进入要占用的一个周期额度；Limit==0 的档位不参与占用。
type DungeonEntryPeriod struct {
	Type  int
	Key   string // crystal.DayKey / crystal.WeekKey
	Limit uint32
}

// DungeonEntryClaim 是 ClaimDungeonEntry 的结果。OK=false 时 MissType/MissUsed
// 指出是哪个档位不够、当时已经用掉多少（用于给玩家和日志一个准确原因）。
type DungeonEntryClaim struct {
	OK       bool
	MissType int
	MissUsed int64
}

// ErrDungeonEntryLimit 是「本次进入被次数上限拒绝」的哨兵错误：
// 调用方按它区分「次数不足」和其它失败（疲劳、门票、目录缺失）。
var ErrDungeonEntryLimit = errors.New("dungeon entry limit reached")

// errDungeonEntryLimitHit 只用于让事务回滚，不会泄漏给调用方。
var errDungeonEntryLimitHit = errors.New("dungeon entry limit hit")

type dungeonEntryQueries interface {
	ClaimDungeonEntry(context.Context, int64, int32, int32, string, int64, string) (int64, error)
	DungeonEntriesUsed(context.Context, int64, int32, int32, string) (int64, error)
}

func (q *sqliteQueries) ClaimDungeonEntry(ctx context.Context, characterID int64, dungeonID, periodType int32, periodKey string, limit int64, updatedAt string) (int64, error) {
	if _, err := q.exec(ctx,
		`INSERT OR IGNORE INTO character_dungeon_entries
		   (character_id, dungeon_id, period_type, period_key, used, updated_at)
		 VALUES(?, ?, ?, ?, 0, ?)`,
		characterID, dungeonID, periodType, periodKey, updatedAt); err != nil {
		return 0, storageError(err)
	}
	result, err := q.exec(ctx,
		`UPDATE character_dungeon_entries
		    SET used = used + 1, updated_at = ?
		  WHERE character_id = ? AND dungeon_id = ?
		    AND period_type = ? AND period_key = ?
		    AND used + 1 <= ?`,
		updatedAt, characterID, dungeonID, periodType, periodKey, limit)
	if err != nil {
		return 0, storageError(err)
	}
	n, err := result.RowsAffected()
	if err != nil {
		return 0, storageError(err)
	}
	return n, nil
}

func (q *sqliteQueries) DungeonEntriesUsed(ctx context.Context, characterID int64, dungeonID, periodType int32, periodKey string) (int64, error) {
	var used int64
	if err := q.queryRow(ctx,
		`SELECT used FROM character_dungeon_entries
		  WHERE character_id = ? AND dungeon_id = ?
		    AND period_type = ? AND period_key = ?`,
		characterID, dungeonID, periodType, periodKey).Scan(&used); err != nil {
		e := storageError(err)
		if errors.Is(e, ErrNotFound) {
			return 0, nil
		}
		return 0, e
	}
	return used, nil
}

// ClaimDungeonEntry 在一个事务内占用本次进入要用的全部周期额度（日 + 周）。
// 任一档位不足都会整体回滚并返回 OK=false；nil error 表示判定完成，调用方按 OK 决定放行/拒绝。
func (s *Store) ClaimDungeonEntry(ctx context.Context, characterID int64, dungeonID uint32, periods []DungeonEntryPeriod) (DungeonEntryClaim, error) {
	claim := DungeonEntryClaim{OK: true}
	stamp := dungeonEntryStamp()
	err := inTx(ctx, s.engine, func(tx txHandle) error {
		q := tx.queries()
		for _, period := range periods {
			if period.Limit == 0 {
				continue
			}
			n, err := q.ClaimDungeonEntry(ctx, characterID, int32(dungeonID), int32(period.Type), period.Key, int64(period.Limit), stamp)
			if err != nil {
				return fmt.Errorf("claim dungeon entry: %w", err)
			}
			if n == 1 {
				continue
			}
			used, err := q.DungeonEntriesUsed(ctx, characterID, int32(dungeonID), int32(period.Type), period.Key)
			if err != nil {
				return fmt.Errorf("read dungeon entry: %w", err)
			}
			claim = DungeonEntryClaim{OK: false, MissType: period.Type, MissUsed: used}
			return errDungeonEntryLimitHit
		}
		return nil
	})
	if errors.Is(err, errDungeonEntryLimitHit) {
		return claim, nil
	}
	if err != nil {
		return DungeonEntryClaim{}, err
	}
	return claim, nil
}

// DungeonEntriesUsed 读取某角色在某周期已进入的次数（准入判定与观测用）。
func (s *Store) DungeonEntriesUsed(ctx context.Context, characterID int64, dungeonID uint32, periodType int, periodKey string) (int64, error) {
	return s.queries.DungeonEntriesUsed(ctx, characterID, int32(dungeonID), int32(periodType), periodKey)
}

func dungeonEntryStamp() string {
	return time.Now().UTC().Format(time.RFC3339Nano)
}
