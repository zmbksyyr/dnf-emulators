package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"errors"
	"fmt"
)

// Unified options: CMD2377 subtype 0x01 carries the account-scoped option
// block (restored through NOTI2826), subtype 0x05 the character-scoped system
// settings block. Both are durable here. 角色设置通过 NOTI2827 的 subtype 5 恢复。
const maxUnifiedOption = 286

type UnifiedOptionEntry struct {
	Position uint16
	Value    uint16
}

func (s *Store) MigrateUnifiedOptions(ctx context.Context) error {
	// SQLite 档没有「逐域建表/加列」这一步：account_unified_options 与
	// character_unified_options 都由服务端的 SQLite 迁移一次建全
	// （见 Store.Migrate 的注释），所以这里无事可做。
	return nil
}

func validateUnifiedEntries(entries []UnifiedOptionEntry) error {
	for _, e := range entries {
		if int(e.Position) >= maxUnifiedOption {
			return fmt.Errorf("unified option index out of range")
		}
	}
	return nil
}

// SaveAccountUnifiedOptions upserts the account option block under the owning
// account's row lock, so a replayed frame is a no-op instead of a double apply.
func (s *Store) SaveAccountUnifiedOptions(ctx context.Context, account int64, entries []UnifiedOptionEntry) error {
	if account == 0 {
		return fmt.Errorf("unified options require an account")
	}
	if len(entries) == 0 {
		return nil
	}
	if e := validateUnifiedEntries(entries); e != nil {
		return e
	}
	tx, e := s.DB.Begin(ctx)
	if e != nil {
		return e
	}
	defer tx.Rollback(ctx)
	// 锁查询：SQLite 侧删掉 FOR UPDATE（没有行锁，写事务由 BEGIN IMMEDIATE 串行化），
	// 谓词与投影不变（服务端 core.sql 的 LockAccountState）。
	if e = tx.QueryRow(ctx, dbx.PGOnly("锁定账号行").Lite(`SELECT 1 FROM accounts WHERE id=?1`), account).Scan(new(int)); e != nil {
		return e
	}
	for _, en := range entries {
		// updated_at 是 TIMESTAMP 列：SQLite 侧存整数微秒，而 now() 在 SQLite 上不存在
		// （会报 no such function）。表达式照抄服务端 settings.sql 的 SaveAccountUnifiedOption。
		if _, e = tx.Exec(ctx, dbx.PGOnly("保存账号统一选项").Lite(`INSERT INTO account_unified_options(account_id,opt_index,value) VALUES(?1,?2,?3)
 ON CONFLICT(account_id,opt_index) DO UPDATE SET value=EXCLUDED.value,updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))`), account, int(en.Position), int(en.Value)); e != nil {
			return e
		}
	}
	return tx.Commit(ctx)
}

// SaveCharacterUnifiedOptions upserts the character settings block, scoped to a
// character owned by the account.
func (s *Store) SaveCharacterUnifiedOptions(ctx context.Context, account, id int64, entries []UnifiedOptionEntry) error {
	if len(entries) == 0 {
		return nil
	}
	if e := validateUnifiedEntries(entries); e != nil {
		return e
	}
	tx, e := s.DB.Begin(ctx)
	if e != nil {
		return e
	}
	defer tx.Rollback(ctx)
	var one int
	// 锁查询：SQLite 侧删掉 FOR UPDATE，谓词与投影不变。
	if e = tx.QueryRow(ctx, dbx.PGOnly("锁定角色设置行").Lite(`SELECT 1 FROM characters WHERE account_id=?1 AND id=?2 AND deleted_at IS NULL`), account, id).Scan(&one); e != nil {
		if errors.Is(e, dbx.ErrNoRows) {
			return fmt.Errorf("unified options character is not owned")
		}
		return e
	}
	for _, en := range entries {
		// updated_at 是 TIMESTAMP 列：SQLite 侧存整数微秒，而 now() 在 SQLite 上不存在
		// （会报 no such function）。表达式照抄服务端 settings.sql 的 SaveCharacterUnifiedOption。
		if _, e = tx.Exec(ctx, dbx.PGOnly("保存角色统一选项").Lite(`INSERT INTO character_unified_options(character_id,opt_index,value) VALUES(?1,?2,?3)
 ON CONFLICT(character_id,opt_index) DO UPDATE SET value=EXCLUDED.value,updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))`), id, int(en.Position), int(en.Value)); e != nil {
			return e
		}
	}
	return tx.Commit(ctx)
}

// AccountUnifiedOptions returns the stored account option overrides for the
// NOTI2826 restore payload.
func (s *Store) AccountUnifiedOptions(ctx context.Context, account int64) (map[uint16]uint16, error) {
	out := map[uint16]uint16{}
	if account == 0 {
		return out, nil
	}
	// 原生账号选项以 0xffff 表示未设置（147575010/147578720），不是有效覆盖值。
	// 历史记录和后续增量均可能保存该哨兵；恢复时沿用模板默认值，避免其中
	// 一项被 MergeAccountOptions 拒绝后，整组已关闭引导也退回默认状态。
	rows, e := s.DB.Query(ctx, dbx.Portable(`SELECT opt_index,value FROM account_unified_options WHERE account_id=$1 AND value<>65535`).
		Op("读取账号统一选项"), account)
	if e != nil {
		return nil, e
	}
	defer rows.Close()
	for rows.Next() {
		var idx, value int
		if e = rows.Scan(&idx, &value); e != nil {
			return nil, e
		}
		out[uint16(idx)] = uint16(value)
	}
	return out, rows.Err()
}

// CharacterUnifiedOptions 读取所属角色的设置增量，兼容已保存但尚未恢复的旧记录。
func (s *Store) CharacterUnifiedOptions(ctx context.Context, account, id int64) (map[uint16]uint16, error) {
	out := map[uint16]uint16{}
	// 归属判定是普通 JOIN，两个引擎逐字可用（服务端 settings.sql 的 CharacterUnifiedOptions
	// 只按 character_id 读，这里的 JOIN 是 GM 侧多出来的归属校验，谓词照旧保留）。
	rows, err := s.DB.Query(ctx, dbx.Portable(`SELECT o.opt_index,o.value FROM character_unified_options o
 JOIN characters c ON c.id=o.character_id
 WHERE c.account_id=$1 AND c.id=$2 AND c.deleted_at IS NULL`).
		Op("读取角色统一选项"), account, id)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	for rows.Next() {
		var index, value uint16
		if err := rows.Scan(&index, &value); err != nil {
			return nil, err
		}
		out[index] = value
	}
	return out, rows.Err()
}
