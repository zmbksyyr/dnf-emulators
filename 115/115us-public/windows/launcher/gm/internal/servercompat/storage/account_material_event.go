package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
)

// CommitAccountMaterialEvent applies an account-scoped material change exactly
// once.
//
// CommitAccountMaterialSweep cannot serve a spend: it is safe to retry only
// because it is state-derived - once swept there is nothing left to move - while
// replaying a spend would deduct the same cubes twice. This variant therefore
// carries the same receipt CommitCharacterEvent uses, keyed by the acting
// character, and locks the account material row alongside the character so two
// characters on one account cannot interleave.
//
// The returned bool reports whether the change was applied (false on an
// idempotent replay). The returned counts are always the post-commit storage
// content, so a replay can still answer the client authoritatively.
func (s *Store) CommitAccountMaterialEvent(ctx context.Context, account, id int64, version, key, model string, apply func(Character, json.RawMessage) (json.RawMessage, json.RawMessage, error)) (Character, json.RawMessage, bool, error) {
	var role Character
	decoded, e := hex.DecodeString(version)
	if e != nil || len(decoded) != 32 || key == "" || len(key) > 200 || model == "" || len(model) > 100 || apply == nil {
		return role, nil, false, fmt.Errorf("invalid account material event")
	}
	tx, e := s.DB.Begin(ctx)
	if e != nil {
		return role, nil, false, e
	}
	defer tx.Rollback(ctx)
	// SQLite 没有行锁，也不认 FOR UPDATE（语法错误）：写事务由 DSN 的 _txlock=immediate
	// 串行化（BEGIN IMMEDIATE），所以 SQLite 分支只删掉这一个词，谓词、投影、ORDER BY
	// 一字不改（口径见服务端 core.sql 的 LockCharacter / sqlite-query-port-guide.md）。
	e = tx.QueryRow(ctx, dbx.PGOnly("锁定角色行").Lite(`SELECT id,account_id,wire_id,name,profession,create_request,config_version,state,created_at FROM characters WHERE account_id=?1 AND id=?2 AND deleted_at IS NULL`), account, id).Scan(&role.ID, &role.AccountID, &role.WireID, &role.Name, &role.Profession, &role.Request, &role.ConfigVersion, &role.State, &role.CreatedAt)
	if e != nil {
		return role, nil, false, e
	}
	if role.ConfigVersion != version {
		return role, nil, false, fmt.Errorf("account material event source mismatch")
	}
	if _, e = tx.Exec(ctx, dbx.Portable(`INSERT INTO account_material_storage(account_id) VALUES($1) ON CONFLICT(account_id) DO NOTHING`).
		Op("初始化账号晶体仓库"), account); e != nil {
		return role, nil, false, e
	}
	var counts json.RawMessage
	// 锁查询：SQLite 侧同样删掉 FOR UPDATE，谓词与投影不变（服务端 LockAccountMaterials 同口径）。
	if e = tx.QueryRow(ctx, dbx.PGOnly("锁定账号晶体仓库").Lite(`SELECT counts FROM account_material_storage WHERE account_id=?1`), account).Scan(&counts); e != nil {
		return role, nil, false, e
	}
	var prior string
	// 幂等回执查询：两个引擎逐字可用，占位符写法由 dbx 改写（服务端 core.sql 的 CharacterEventModel）。
	e = tx.QueryRow(ctx, dbx.Portable(`SELECT model FROM character_events WHERE character_id=$1 AND event_key=$2`).
		Op("查账号晶体事件回执"), id, key).Scan(&prior)
	if e == nil {
		if prior != model {
			return role, nil, false, fmt.Errorf("account material event model mismatch")
		}
		// Replayed request: the deduction already happened. Hand back the state
		// as it stands so the caller can still acknowledge with real counts.
		return role, counts, false, tx.Commit(ctx)
	}
	if !errors.Is(e, dbx.ErrNoRows) {
		return role, nil, false, e
	}
	state, updated, e := apply(role, counts)
	if e != nil {
		return role, nil, false, e
	}
	if !json.Valid(state) || !json.Valid(updated) {
		return role, nil, false, fmt.Errorf("invalid account material JSON")
	}
	if _, e = tx.Exec(ctx, dbx.Portable(`INSERT INTO character_events(character_id,event_key,config_version,model,outcome) VALUES($1,$2,$3,$4,$5)`).
		Op("记录账号晶体事件回执"), id, key, version, model, updated); e != nil {
		return role, nil, false, e
	}
	if _, e = tx.Exec(ctx, dbx.Portable(`UPDATE characters SET state=$2 WHERE id=$1`).
		Op("保存角色状态"), id, state); e != nil {
		return role, nil, false, e
	}
	// updated_at 是 TIMESTAMP 列：SQLite 侧存整数微秒，而 now() 在 SQLite 上不存在
	// （会报 no such function）。表达式照抄服务端 inventory.sql 的 SaveAccountMaterials。
	if _, e = tx.Exec(ctx, dbx.PGOnly("保存账号晶体仓库").Lite(`UPDATE account_material_storage SET counts=?2,updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) WHERE account_id=?1`), account, updated); e != nil {
		return role, nil, false, e
	}
	if e = tx.Commit(ctx); e != nil {
		return role, nil, false, e
	}
	role.State = state
	return role, updated, true, nil
}
