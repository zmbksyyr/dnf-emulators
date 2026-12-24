package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"encoding/hex"
	"encoding/json"
	"fmt"
)

// Account material storage keeps the seventeen account-shared material
// stacks (colored cube fragments, souls, old souls) per account. The client
// pins them to list 35 at fixed slots 363..379; see
// docs/protocol/next43-account-material-storage.md.
func (s *Store) MigrateAccountMaterials(ctx context.Context) error {
	// SQLite 档没有「逐域建表/加列」这一步：schema 由服务端的 SQLite 迁移一次建全
	// （见 Store.Migrate 的注释），所以这里无事可做。
	return nil
}

// AccountMaterials returns the stored counts document, or NULL when the
// account never used the storage.
func (s *Store) AccountMaterials(ctx context.Context, account int64) (json.RawMessage, error) {
	var counts json.RawMessage
	// counts 在两个引擎里都是 JSON 列（SQLite 是 BLOB），参数与投影都不需要分叉，
	// 只是占位符写法不同 —— 与服务端 inventory.sql 的 AccountMaterials 逐字一致。
	e := s.DB.QueryRow(ctx, dbx.Portable(`SELECT counts FROM account_material_storage WHERE account_id=$1`).
		Op("读取账号晶体仓库"), account).Scan(&counts)
	if e != nil {
		return nil, e
	}
	return counts, nil
}

// CommitAccountMaterialSweep atomically rewrites one character's state and
// the owning account's material counts. Unlike CommitCharacterEvent it takes
// no event key: a sweep is a pure function of current state (once the stacks
// move out of the bag nothing is left to sweep), so replaying it cannot
// double-apply.
func (s *Store) CommitAccountMaterialSweep(ctx context.Context, account, id int64, version string, apply func(Character, json.RawMessage) (json.RawMessage, json.RawMessage, error)) (Character, json.RawMessage, error) {
	var role Character
	decoded, e := hex.DecodeString(version)
	if e != nil || len(decoded) != 32 || apply == nil {
		return role, nil, fmt.Errorf("invalid account material sweep")
	}
	tx, e := s.DB.Begin(ctx)
	if e != nil {
		return role, nil, e
	}
	defer tx.Rollback(ctx)
	// SQLite 没有行锁，也不认 FOR UPDATE（语法错误）：写事务由 DSN 的 _txlock=immediate
	// 串行化（BEGIN IMMEDIATE），所以 SQLite 分支只删掉这一个词，谓词、投影、ORDER BY
	// 一字不改（口径见服务端 core.sql 的 LockCharacter / sqlite-query-port-guide.md）。
	e = tx.QueryRow(ctx, dbx.PGOnly("锁定角色行").Lite(`SELECT id,account_id,wire_id,name,profession,create_request,config_version,state,created_at FROM characters WHERE account_id=?1 AND id=?2 AND deleted_at IS NULL`), account, id).Scan(&role.ID, &role.AccountID, &role.WireID, &role.Name, &role.Profession, &role.Request, &role.ConfigVersion, &role.State, &role.CreatedAt)
	if e != nil {
		return role, nil, e
	}
	if role.ConfigVersion != version {
		return role, nil, fmt.Errorf("account material sweep source mismatch")
	}
	if _, e = tx.Exec(ctx, dbx.Portable(`INSERT INTO account_material_storage(account_id) VALUES($1) ON CONFLICT(account_id) DO NOTHING`).
		Op("初始化账号晶体仓库"), account); e != nil {
		return role, nil, e
	}
	var counts json.RawMessage
	// 锁查询：SQLite 侧同样删掉 FOR UPDATE，谓词与投影不变（服务端 LockAccountMaterials 同口径）。
	if e = tx.QueryRow(ctx, dbx.PGOnly("锁定账号晶体仓库").Lite(`SELECT counts FROM account_material_storage WHERE account_id=?1`), account).Scan(&counts); e != nil {
		return role, nil, e
	}
	state, updated, e := apply(role, counts)
	if e != nil {
		return role, nil, e
	}
	if !json.Valid(state) || !json.Valid(updated) {
		return role, nil, fmt.Errorf("invalid account material JSON")
	}
	if _, e = tx.Exec(ctx, dbx.Portable(`UPDATE characters SET state=$2 WHERE id=$1`).
		Op("保存角色状态"), id, state); e != nil {
		return role, nil, e
	}
	// updated_at 是 TIMESTAMP 列：SQLite 侧存整数微秒，而 now() 在 SQLite 上不存在
	// （会报 no such function）。表达式照抄服务端 inventory.sql 的 SaveAccountMaterials。
	if _, e = tx.Exec(ctx, dbx.PGOnly("保存账号晶体仓库").Lite(`UPDATE account_material_storage SET counts=?2,updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) WHERE account_id=?1`), account, updated); e != nil {
		return role, nil, e
	}
	if e = tx.Commit(ctx); e != nil {
		return role, nil, e
	}
	role.State = state
	return role, updated, nil
}
