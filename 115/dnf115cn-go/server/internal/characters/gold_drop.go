package characters

import (
	"context"
	"fmt"
)

func (s *Store) CollectGold(ctx context.Context, role int64, key string, amount uint32) (uint32, error) {
	if role <= 0 || key == "" || amount == 0 {
		return 0, fmt.Errorf("invalid owned gold drop")
	}
	if _, e := s.db.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS gold_pickups(origin TEXT PRIMARY KEY,character_id INTEGER NOT NULL,amount INTEGER NOT NULL)`); e != nil {
		return 0, e
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return 0, e
	}
	defer tx.Rollback()
	result, e := tx.ExecContext(ctx, "INSERT OR IGNORE INTO gold_pickups VALUES(?,?,?)", key, role, amount)
	if e != nil {
		return 0, e
	}
	n, e := result.RowsAffected()
	if e != nil {
		return 0, e
	}
	var owner int64
	var recorded uint32
	if e = tx.QueryRowContext(ctx, "SELECT character_id,amount FROM gold_pickups WHERE origin=?", key).Scan(&owner, &recorded); e != nil {
		return 0, e
	}
	if owner != role || recorded != amount {
		return 0, fmt.Errorf("gold pickup receipt mismatch")
	}
	if n == 1 {
		// 列名必须显式写出:钱包表在时装/点券那轮加了 cera、cera_seeded 两列,
		// 不带列名的 `INSERT INTO wallets VALUES(?,?)` 会变成"4 列只给 2 个值"而报错,
		// 整笔捡取被拒 —— 2026-09-17 实测就是"金币不自动捡"的成因。
		if _, e = tx.ExecContext(ctx, "INSERT INTO wallets(character_id,gold) VALUES(?,?) ON CONFLICT(character_id) DO UPDATE SET gold=gold+excluded.gold", role, amount); e != nil {
			return 0, e
		}
	}
	var balance uint64
	if e = tx.QueryRowContext(ctx, "SELECT gold FROM wallets WHERE character_id=?", role).Scan(&balance); e != nil {
		return 0, e
	}
	if balance > uint64(^uint32(0)) {
		return 0, fmt.Errorf("wallet overflow")
	}
	return uint32(balance), tx.Commit()
}
