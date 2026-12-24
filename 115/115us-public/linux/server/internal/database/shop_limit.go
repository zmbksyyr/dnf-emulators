package database

import (
	"context"
	"errors"
	"fmt"
	"time"
)

// 账号维度商店限购（account_shop_limits，迁移 0047）。
//
// 限购的判定与扣减必须在购买事务内一次完成：
//   - 先 INSERT OR IGNORE 确保 (账号, 商店, 模板, 周期) 行存在；
//   - 再用条件 UPDATE 原子地 bought += 本次件数，条件 bought+add <= limit；
//   - RowsAffected==1 才算命中额度，否则整笔购买返回错误并回滚。
//
// 禁止先 SELECT 再写：两笔并发会同时看到 bought<limit 而各扣一次。
// 周期键由调用方生成：周复用 crystal.WeekKey（UTC+8 周一日期），月为
// crystal.MonthKey（UTC+8 自然月），永久使用固定键 ShopLimitPermanentKey。

const (
	// ShopLimitPeriodWeekly 对应迁移 0047 的 period_type=1。
	ShopLimitPeriodWeekly = 1
	// ShopLimitPeriodMonthly 对应迁移 0047 的 period_type=2。
	ShopLimitPeriodMonthly = 2
	// ShopLimitPeriodPermanent 对应迁移 0047 的 period_type=3。
	ShopLimitPeriodPermanent = 3

	// ShopLimitPermanentKey 是永久限购的固定周期键。
	ShopLimitPermanentKey = "all"
)

type shopLimitQueries interface {
	ClaimAccountShopLimit(context.Context, int64, int32, int32, int32, string, int64, int64, string) (int64, error)
	AccountShopLimitBought(context.Context, int64, int32, int32, int32, string) (int64, error)
}

func (q *sqliteQueries) ClaimAccountShopLimit(ctx context.Context, accountID int64, shopID, template, periodType int32, periodKey string, add, limit int64, updatedAt string) (int64, error) {
	if _, err := q.exec(ctx,
		`INSERT OR IGNORE INTO account_shop_limits
		   (account_id, shop_id, template, period_type, period_key, bought, updated_at)
		 VALUES(?, ?, ?, ?, ?, 0, ?)`,
		accountID, shopID, template, periodType, periodKey, updatedAt); err != nil {
		return 0, storageError(err)
	}
	result, err := q.exec(ctx,
		`UPDATE account_shop_limits
		    SET bought = bought + ?, updated_at = ?
		  WHERE account_id = ? AND shop_id = ? AND template = ?
		    AND period_type = ? AND period_key = ?
		    AND bought + ? <= ?`,
		add, updatedAt, accountID, shopID, template, periodType, periodKey, add, limit)
	if err != nil {
		return 0, storageError(err)
	}
	n, err := result.RowsAffected()
	if err != nil {
		return 0, storageError(err)
	}
	return n, nil
}

func (q *sqliteQueries) AccountShopLimitBought(ctx context.Context, accountID int64, shopID, template, periodType int32, periodKey string) (int64, error) {
	var bought int64
	if err := q.queryRow(ctx,
		`SELECT bought FROM account_shop_limits
		  WHERE account_id = ? AND shop_id = ? AND template = ?
		    AND period_type = ? AND period_key = ?`,
		accountID, shopID, template, periodType, periodKey).Scan(&bought); err != nil {
		e := storageError(err)
		if errors.Is(e, ErrNotFound) {
			return 0, nil
		}
		return 0, e
	}
	return bought, nil
}

func shopLimitStamp() string {
	return time.Now().UTC().Format(time.RFC3339Nano)
}

// ClaimAccountShopLimit 在购买事务内原子占用 count 件额度。
// 返回 (当前已购, 是否命中)。未命中时调用方必须返回错误让整笔购买回滚。
func (tx *Tx) ClaimAccountShopLimit(ctx context.Context, shopID, template uint32, periodType int, periodKey string, count, limit uint32) (uint32, bool, error) {
	if limit == 0 {
		return 0, true, nil // 未配置上限：不限制
	}
	add := count
	if add == 0 {
		add = 1
	}
	if add > limit {
		return 0, false, nil
	}
	n, err := tx.queries.ClaimAccountShopLimit(ctx, tx.accountID, int32(shopID), int32(template), int32(periodType), periodKey, int64(add), int64(limit), shopLimitStamp())
	if err != nil {
		return 0, false, fmt.Errorf("claim account shop limit: %w", err)
	}
	if n == 1 {
		return add, true, nil
	}
	bought, err := tx.queries.AccountShopLimitBought(ctx, tx.accountID, int32(shopID), int32(template), int32(periodType), periodKey)
	if err != nil {
		return 0, false, fmt.Errorf("read account shop limit: %w", err)
	}
	return uint32(bought), false, nil
}

// AccountShopLimitBought 读取某账号在某周期内已购买的件数（诊断与测试用）。
func (s *Store) AccountShopLimitBought(ctx context.Context, accountID int64, shopID, template uint32, periodType int, periodKey string) (int64, error) {
	return s.queries.AccountShopLimitBought(ctx, accountID, int32(shopID), int32(template), int32(periodType), periodKey)
}
