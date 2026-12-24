package database

import (
	"context"
	"errors"
	"fmt"
	"time"
)

// 商店来源发放台账（shop_grant_ledger）。
//
// 商店在售的装备容器是「可堆叠道具」，装备要到开箱时才落地；购买时无法给装备
// 实例打 source_shop 标记，因此用一张 (character_id, template) 的余额表把
// 「买了几个容器」与「开箱时要不要把内容物标成商店来源」桥接起来：
//
//   - 购买事务内 AddShopGrant：remaining += 本次购入件数；
//   - 开箱事务内 TakeShopGrant：remaining > 0 才 remaining -= 1，命中则标记内容物。
//
// 两个动作都必须与背包变更同事务：失败回滚时台账一并回滚，不能出现
// 「货没到手却留下额度」或「货到手却没有额度」。

type shopGrantQueries interface {
	AddShopGrant(context.Context, int64, int32, int64, string) error
	TakeShopGrant(context.Context, int64, int32, string) (int64, error)
	ShopGrantRemaining(context.Context, int64, int32) (int64, error)
}

func (q *sqliteQueries) AddShopGrant(ctx context.Context, characterID int64, template int32, add int64, updatedAt string) error {
	_, err := q.exec(ctx,
		`INSERT INTO shop_grant_ledger(character_id, template, remaining, updated_at)
		 VALUES(?, ?, ?, ?)
		 ON CONFLICT(character_id, template) DO UPDATE SET
		   remaining = shop_grant_ledger.remaining + excluded.remaining,
		   updated_at = excluded.updated_at`,
		characterID, template, add, updatedAt)
	return storageError(err)
}

// TakeShopGrant 用条件更新原子地消耗 1 件额度：并发下只有 RowsAffected==1 的那笔
// 算命中。禁止先 SELECT 再写，否则两笔并发会同时看到 remaining>0 而各扣一次。
func (q *sqliteQueries) TakeShopGrant(ctx context.Context, characterID int64, template int32, updatedAt string) (int64, error) {
	result, err := q.exec(ctx,
		`UPDATE shop_grant_ledger
		    SET remaining = remaining - 1, updated_at = ?
		  WHERE character_id = ? AND template = ? AND remaining > 0`,
		updatedAt, characterID, template)
	if err != nil {
		return 0, storageError(err)
	}
	n, err := result.RowsAffected()
	if err != nil {
		return 0, storageError(err)
	}
	return n, nil
}

func (q *sqliteQueries) ShopGrantRemaining(ctx context.Context, characterID int64, template int32) (int64, error) {
	var remaining int64
	if err := q.queryRow(ctx,
		`SELECT remaining FROM shop_grant_ledger WHERE character_id = ? AND template = ?`,
		characterID, template).Scan(&remaining); err != nil {
		e := storageError(err)
		if errors.Is(e, ErrNotFound) {
			return 0, nil
		}
		return 0, e
	}
	return remaining, nil
}

func shopGrantStamp() string {
	return time.Now().UTC().Format(time.RFC3339Nano)
}

// AddShopGrant 登记本次购入的待标记容器件数，必须在购买事务内调用。
func (tx *Tx) AddShopGrant(ctx context.Context, template, count uint32) error {
	if count == 0 {
		return nil
	}
	if err := tx.queries.AddShopGrant(ctx, tx.characterID, int32(template), int64(count), shopGrantStamp()); err != nil {
		return fmt.Errorf("add shop grant: %w", err)
	}
	return nil
}

// TakeShopGrant 原子消耗 1 件待标记额度；返回 false 表示没有额度，调用方不得标记来源。
func (tx *Tx) TakeShopGrant(ctx context.Context, template uint32) (bool, error) {
	n, err := tx.queries.TakeShopGrant(ctx, tx.characterID, int32(template), shopGrantStamp())
	if err != nil {
		return false, fmt.Errorf("take shop grant: %w", err)
	}
	return n == 1, nil
}

// ShopGrantRemaining 读取剩余待标记额度（诊断与测试用）。
func (tx *Tx) ShopGrantRemaining(ctx context.Context, template uint32) (int64, error) {
	return tx.queries.ShopGrantRemaining(ctx, tx.characterID, int32(template))
}

// ShopGrantRemaining 读取某角色某模板的剩余待标记额度（诊断与测试用）。
func (s *Store) ShopGrantRemaining(ctx context.Context, characterID int64, template uint32) (int64, error) {
	return s.queries.ShopGrantRemaining(ctx, characterID, int32(template))
}
