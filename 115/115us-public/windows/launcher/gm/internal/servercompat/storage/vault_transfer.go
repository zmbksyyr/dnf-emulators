package storage

import (
	"context"
	"crypto/sha256"
	"dfolauncher/gm/internal/dbx"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
)

// CommitVaultTransfer locks character before vault, matching character writes.
// The callback validates and pre-encodes replies before either state is saved.
// Replay returns current states; it never reinstalls an earlier bag snapshot.
func (s *Store) CommitVaultTransfer(ctx context.Context, account, id int64, source, vaultVersion, key string, request []byte,
	apply func(Character, VaultState) (json.RawMessage, json.RawMessage, error)) (Character, VaultState, bool, error) {
	var role Character
	var v VaultState
	fail := func(e error) (Character, VaultState, bool, error) { return Character{}, VaultState{}, false, e }
	a, e := hex.DecodeString(source)
	b, f := hex.DecodeString(vaultVersion)
	if e != nil || f != nil || len(a) != 32 || len(b) != 32 || account <= 0 || id <= 0 || len(key) == 0 || len(key) > 200 || len(request) == 0 || apply == nil {
		return fail(fmt.Errorf("invalid vault transfer"))
	}
	tx, e := s.DB.Begin(ctx)
	if e != nil {
		return fail(e)
	}
	defer tx.Rollback(ctx)
	// 顺序是「先角色、后金库」，与角色的其它写入一致。两处 FOR UPDATE 在 SQLite 都
	// 没有对应语法：写事务由 DSN 的 _txlock=immediate 串行化，所以 SQLite 分支只删掉
	// 这个词，谓词与投影一字不改。
	e = tx.QueryRow(ctx, dbx.PGOnly("锁定金库转移角色行").Lite(`SELECT id,account_id,wire_id,name,profession,create_request,config_version,state,created_at FROM characters WHERE id=?1 AND account_id=?2 AND deleted_at IS NULL`), id, account).Scan(&role.ID, &role.AccountID, &role.WireID, &role.Name, &role.Profession, &role.Request, &role.ConfigVersion, &role.State, &role.CreatedAt)
	if e != nil {
		return fail(e)
	}
	e = tx.QueryRow(ctx, dbx.PGOnly("锁定转移中的个人金库行").Lite(`SELECT slots,items,config_version FROM character_vaults WHERE character_id=?1`), id).Scan(&v.Slots, &v.Items, &v.ConfigVersion)
	if e != nil {
		return fail(e)
	}
	if role.ConfigVersion != source || v.ConfigVersion != vaultVersion {
		return fail(fmt.Errorf("vault transfer source mismatch"))
	}
	model := fmt.Sprintf("vault-stack-v1:%x", sha256.Sum256(request))
	var prior string
	// 幂等流水与角色存档的读写没有方言差异（outcome 在两个引擎都由 []byte 收下），
	// 只是占位符写法不同。
	e = tx.QueryRow(ctx, dbx.Portable(`SELECT model FROM character_events WHERE character_id=$1 AND event_key=$2`).
		Op("查金库转移流水"), id, key).Scan(&prior)
	if e == nil {
		if prior != model {
			return fail(fmt.Errorf("vault transfer replay conflict"))
		}
		if e = tx.Commit(ctx); e != nil {
			return fail(e)
		}
		return role, v, false, nil
	}
	if !errors.Is(e, dbx.ErrNoRows) {
		return fail(e)
	}
	state, items, e := apply(role, v)
	if e != nil {
		return fail(e)
	}
	var obj map[string]json.RawMessage
	var rows []json.RawMessage
	if json.Unmarshal(state, &obj) != nil || obj == nil || json.Unmarshal(items, &rows) != nil || rows == nil {
		return fail(fmt.Errorf("invalid vault transfer state"))
	}
	if _, e = tx.Exec(ctx, dbx.Portable(`UPDATE characters SET state=$2 WHERE id=$1`).Op("保存转移后的角色存档"), id, state); e != nil {
		return fail(e)
	}
	// updated_at=now() 必须分叉：SQLite 的时间列是整数微秒，没有 now() 函数
	// （服务端 SavePrimaryVaultItems 同一写法）。
	if _, e = tx.Exec(ctx, dbx.PGOnly("保存转移后的个人金库物品").Lite(`UPDATE character_vaults SET items=?2,updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) WHERE character_id=?1`), id, items); e != nil {
		return fail(e)
	}
	// outcome 的 JSON 字面量要按 SQLite 的列类型写成 BLOB：JSON 列在 SQLite 里是 BLOB，
	// 服务端 sqlite 树里的 JSON 缺省值也一律写成 CAST(... AS BLOB)（例如
	// CAST('[]' AS BLOB)）。PG 侧保留 '{}'（由 jsonb 列类型隐式转型），所以这条不能
	// 用 Portable，必须手工分叉。
	if _, e = tx.Exec(ctx, dbx.PGOnly("记录金库转移流水").Lite(`INSERT INTO character_events(character_id,event_key,config_version,model,outcome) VALUES(?1,?2,?3,?4,CAST('{}' AS BLOB))`), id, key, source, model); e != nil {
		return fail(e)
	}
	if e = tx.Commit(ctx); e != nil {
		return fail(e)
	}
	role.State = state
	v.Items = items
	return role, v, true, nil
}
