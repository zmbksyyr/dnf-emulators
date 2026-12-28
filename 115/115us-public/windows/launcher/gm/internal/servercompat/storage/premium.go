package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"errors"
	"fmt"
	"time"
)

const (
	PremiumConqueror uint8 = 22
	PremiumTactician uint8 = 27
	PremiumGabriel   uint8 = 73
	PremiumGrowth    uint8 = 79
	PremiumCube      uint8 = 92
	PremiumNeoBasic  uint8 = 117
	PremiumNeoPlus   uint8 = 118
)

func (s *Store) MigratePremiums(ctx context.Context) error {
	// SQLite 档没有「逐域建表/加列」这一步：schema 由服务端的 SQLite 迁移一次建全
	// （见 Store.Migrate 的注释），所以这里无事可做。
	return nil
}

// ActivePremiums returns the account timers consumed by the character-select
// payload. Expired rows stay in the table for audit but are not advertised.
func (s *Store) ActivePremiums(ctx context.Context, account int64, now time.Time) ([]CashPremium, error) {
	if s == nil || s.DB == nil {
		return nil, nil
	}
	// end_time 在两个引擎里都是普通整数 epoch（不是 TIMESTAMP），参数是 Go 侧算好的
	// Unix 秒，SQLite 逐字可用（服务端 commerce.sql 的 ActivePremiums）。
	rows, err := s.DB.Query(ctx, dbx.Portable(`SELECT premium_type,end_time FROM account_premiums WHERE account_id=$1 AND end_time>$2 ORDER BY premium_type`).
		Op("读取有效账号契约"), account, now.Unix())
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	out := []CashPremium{}
	for rows.Next() {
		var typ int16
		var end int64
		if err := rows.Scan(&typ, &end); err != nil {
			return nil, err
		}
		remaining := end - now.Unix()
		if typ > 0 && typ <= 255 && remaining > 0 {
			out = append(out, CashPremium{Type: uint8(typ), EndTime: end, RemainingSecond: remaining})
		}
	}
	return out, rows.Err()
}

// HasActivePremium checks if a specific premium contract is currently active for an account.
func (s *Store) HasActivePremium(ctx context.Context, account int64, premiumType uint8, now time.Time) (bool, error) {
	if s == nil || s.DB == nil {
		return false, nil
	}
	var exists bool
	// end_time 是普通整数 epoch，比较不需要分叉（服务端 commerce.sql 的 HasActivePremium）。
	err := s.DB.QueryRow(ctx, dbx.Portable(`SELECT EXISTS(SELECT 1 FROM account_premiums WHERE account_id=$1 AND premium_type=$2 AND end_time>$3)`).
		Op("检查账号契约是否有效"), account, premiumType, now.Unix()).Scan(&exists)
	return exists, err
}

// ActivePremiumSet returns a set of currently active premium types for fast lookups.
func (s *Store) ActivePremiumSet(ctx context.Context, account int64, now time.Time) (map[uint8]bool, error) {
	premiums, err := s.ActivePremiums(ctx, account, now)
	if err != nil {
		return nil, err
	}
	set := make(map[uint8]bool, len(premiums))
	for _, p := range premiums {
		set[p.Type] = true
	}
	return set, nil
}

// ActivatePremium updates the account contract timer atomically and returns the new end_time.
func (s *Store) ActivatePremium(ctx context.Context, account int64, premiumType uint8, durationSecond int64) (int64, error) {
	if s == nil || s.DB == nil {
		return 0, fmt.Errorf("storage unavailable")
	}
	if durationSecond <= 0 {
		return 0, fmt.Errorf("invalid premium duration")
	}
	tx, err := s.DB.Begin(ctx)
	if err != nil {
		return 0, err
	}
	defer tx.Rollback(ctx)

	now := time.Now().Unix()
	var oldEnd int64
	// 锁查询：SQLite 侧删掉 FOR UPDATE（没有行锁，写事务由 BEGIN IMMEDIATE 串行化），
	// 谓词与投影不变（服务端 commerce.sql 的 LockPremiumExpiry）。
	err = tx.QueryRow(ctx, dbx.PGOnly("锁定账号契约到期时间").Lite(`SELECT end_time FROM account_premiums WHERE account_id=?1 AND premium_type=?2`), account, premiumType).Scan(&oldEnd)
	if err != nil && !errors.Is(err, dbx.ErrNoRows) {
		return 0, err
	}
	base := now
	if oldEnd > base {
		base = oldEnd
	}
	end := base + durationSecond
	if end <= base {
		return 0, fmt.Errorf("premium expiry overflow")
	}
	// updated_at 是 TIMESTAMP 列：SQLite 侧存整数微秒，而 now() 在 SQLite 上不存在
	// （会报 no such function）。表达式照抄服务端 commerce.sql 的 SavePremiumExpiry。
	_, err = tx.Exec(ctx, dbx.PGOnly("续期账号契约").Lite(`INSERT INTO account_premiums(account_id,premium_type,end_time,updated_at) VALUES(?1,?2,?3,(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))) ON CONFLICT(account_id,premium_type) DO UPDATE SET end_time=EXCLUDED.end_time,updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))`), account, premiumType, end)
	if err != nil {
		return 0, err
	}
	if err = tx.Commit(ctx); err != nil {
		return 0, err
	}
	return end, nil
}
