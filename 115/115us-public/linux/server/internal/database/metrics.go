package database

import (
	"context"
	"time"

	"dfolan/internal/crystal"
)

// 日聚合观测（daily_metrics，迁移 0047）。
//
// day 统一使用 crystal.DayKey（UTC+8 自然日），与 crystal.WeekKey 同一时区口径。
// 四项观测共用一张表，用 metric 维度区分：
//   - reroll_success / reroll_failure：重铸成功/失败次数（failure 的 position 是原因）
//   - affix_key：词缀 key 分布（position=部位，key=词缀 key）
//   - drop_result：掉落命中/降级（position=ok|pool_not_ready|generate_failed|write_failed）
//   - 晶体日桶不写入本表：crystal_ledger 已是唯一流水，按 day 聚合查询即可
//     （见 Store.CrystalDailyBuckets），避免双写产生对账差。
//
// 写入侧由 internal/observation 在内存累计后批量 upsert；这里只提供幂等自增。

type DailyMetric struct {
	Metric   string `json:"metric"`
	Position string `json:"position"`
	Key      int64  `json:"key"`
	Count    int64  `json:"count"`
}

// CrystalDailyBucket 是某账号某 UTC+8 自然日的晶体产出/消耗桶。
type CrystalDailyBucket struct {
	Tier      string `json:"tier"`
	Direction string `json:"direction"`
	Amount    int64  `json:"amount"`
}

type dailyMetricQueries interface {
	AddDailyMetrics(context.Context, string, []DailyMetric) error
	CrystalDailyBuckets(context.Context, string, string) ([]CrystalDailyBucket, error)
}

func (q *sqliteQueries) AddDailyMetrics(ctx context.Context, day string, rows []DailyMetric) error {
	for _, row := range rows {
		if row.Count == 0 {
			continue
		}
		if _, err := q.exec(ctx,
			`INSERT INTO daily_metrics(day, metric, position, key, count)
			 VALUES(?, ?, ?, ?, ?)
			 ON CONFLICT(day, metric, position, key) DO UPDATE SET
			   count = daily_metrics.count + excluded.count`,
			day, row.Metric, row.Position, row.Key, row.Count); err != nil {
			return storageError(err)
		}
	}
	return nil
}

func (q *sqliteQueries) CrystalDailyBuckets(ctx context.Context, from, to string) ([]CrystalDailyBucket, error) {
	rows, err := q.query(ctx, `
		SELECT tier, direction, SUM(amount)
		  FROM crystal_ledger
		 WHERE created_at >= ? AND created_at < ?
		 GROUP BY tier, direction
		 ORDER BY tier, direction`, from, to)
	if err != nil {
		return nil, storageError(err)
	}
	defer rows.Close()
	var out []CrystalDailyBucket
	for rows.Next() {
		var bucket CrystalDailyBucket
		if err := rows.Scan(&bucket.Tier, &bucket.Direction, &bucket.Amount); err != nil {
			return nil, storageError(err)
		}
		out = append(out, bucket)
	}
	return out, storageError(rows.Err())
}

// AddDailyMetrics 批量累加日聚合计数。调用方负责按 day 分组。
func (s *Store) AddDailyMetrics(ctx context.Context, day string, rows []DailyMetric) error {
	return s.queries.AddDailyMetrics(ctx, day, rows)
}

// CrystalDailyBuckets 返回某个 UTC+8 自然日（YYYY-MM-DD）的晶体产出/消耗桶。
// 数据直接来自 crystal_ledger，不额外写观测表。
func (s *Store) CrystalDailyBuckets(ctx context.Context, day string) ([]CrystalDailyBucket, error) {
	from, to, err := crystal.DayBounds(day)
	if err != nil {
		return nil, err
	}
	return s.queries.CrystalDailyBuckets(ctx, from.Format(time.RFC3339), to.Format(time.RFC3339))
}
