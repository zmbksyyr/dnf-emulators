package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"errors"
)

// DeleteCharacter retains all role state and dependent receipts. A name stays
// reserved while archived. Matching slot AND exact confirmation name prevents
// a retried old slot from deleting its newly shifted neighbour.
func (s *Store) DeleteCharacter(ctx context.Context, account int64, slot uint16, name string) (int64, error) {
	tx, e := s.DB.Begin(ctx)
	if e != nil {
		return 0, e
	}
	defer tx.Rollback(ctx)
	var owner int64
	// 锁查询：SQLite 侧删掉 FOR UPDATE（没有行锁，写事务由 BEGIN IMMEDIATE 串行化），
	// 谓词与投影不变（服务端 core.sql 的 LockAccount）。
	if e = tx.QueryRow(ctx, dbx.PGOnly("锁定账号行").Lite(`SELECT id FROM accounts WHERE id=?1`), account).Scan(&owner); e != nil {
		return 0, e
	}
	var id int64
	var actual string
	// 两处分叉：FOR UPDATE 删除（同上）；SQLite 只认 LIMIT 在前、OFFSET 在后，
	// 而 PostgreSQL 两种顺序都行 —— 占位符编号 ?2 与 $2 一一对应，所以参数顺序不用动。
	e = tx.QueryRow(ctx, dbx.PGOnly("按角色位查待删除角色").Lite(`SELECT id,name FROM characters WHERE account_id=?1 AND deleted_at IS NULL ORDER BY wire_id LIMIT 1 OFFSET ?2`), account, int(slot)).Scan(&id, &actual)
	if e != nil {
		return 0, e
	}
	if name == "" || actual != name {
		return 0, errors.New("delete confirmation does not match current roster")
	}
	// deleted_at 是 TIMESTAMP 列：SQLite 侧存整数微秒，而 now() 在 SQLite 上不存在
	// （会报 no such function）。表达式照抄服务端 core.sql 的 ArchiveCharacter。
	if _, e = tx.Exec(ctx, dbx.PGOnly("归档角色").Lite(`UPDATE characters SET deleted_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) WHERE id=?1 AND account_id=?2 AND deleted_at IS NULL`), id, account); e != nil {
		return 0, e
	}
	if e = tx.Commit(ctx); e != nil {
		return 0, e
	}
	return id, nil
}
