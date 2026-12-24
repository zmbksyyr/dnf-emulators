package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"encoding/json"
	"errors"
	"fmt"
)

type AccountVaultState struct {
	Slots uint16
	Gold  uint32
	Items json.RawMessage
}

func (s *Store) MigrateAccountVault(ctx context.Context) error {
	// SQLite 档没有「逐域建表/加列」这一步：account_vaults 与 account_vault_events
	// 都由服务端的 SQLite 迁移一次建全（见 Store.Migrate 的注释），所以这里无事可做。
	return nil
}

func (s *Store) LoadAccountVault(ctx context.Context, account, character int64) (AccountVaultState, error) {
	var v AccountVaultState
	// 不存在的金库只是返回未开通状态，登录本身不会免费创建。
	//
	// 只有缺省值那一处要分叉：SQLite 的 JSON 列是 BLOB，'[]' 若按 TEXT 落进去就与列的
	// 存储类不一致，所以缺省值写成 CAST('[]' AS BLOB)（服务端 LoadAccountVault 同一写法）。
	// slots/gold 的列宽与 PG 一致，直接扫进 uint16/uint32。
	err := s.DB.QueryRow(ctx, dbx.PGOnly("读取账号金库").Lite(`SELECT coalesce(v.slots,0),coalesce(v.gold,0),coalesce(v.items,CAST('[]' AS BLOB))
 FROM characters c LEFT JOIN account_vaults v ON v.account_id=c.account_id
 WHERE c.id=?2 AND c.account_id=?1 AND c.deleted_at IS NULL`), account, character).Scan(&v.Slots, &v.Gold, &v.Items)
	return v, err
}

// 固定锁顺序为角色、共享材料、账号金库；沿用材料归集的顺序，跨角色
// 操作共享同一金库行锁。扣费、升级与事件回执一并提交，失败全部回滚。
func (s *Store) CommitAccountVault(ctx context.Context, account, character int64, version, key string, operation uint16,
	apply func(Character, json.RawMessage, AccountVaultState) (json.RawMessage, json.RawMessage, AccountVaultState, error),
) (Character, json.RawMessage, AccountVaultState, bool, error) {
	var role Character
	var materials json.RawMessage
	var vault AccountVaultState
	if apply == nil || account <= 0 || character <= 0 || len(version) != 64 || key == "" || len(key) > 200 {
		return role, materials, vault, false, fmt.Errorf("账号金库事务参数无效")
	}
	tx, err := s.DB.Begin(ctx)
	if err != nil {
		return role, materials, vault, false, err
	}
	defer tx.Rollback(ctx)
	// 下面三处 FOR UPDATE（角色行、材料行、金库行）在 SQLite 都没有对应语法：
	// 行锁由 DSN 的 _txlock=immediate（BEGIN IMMEDIATE）整库串行化取代，
	// 所以 SQLite 分支只删掉这个词，谓词、投影与顺序一字不改 —— 固定锁顺序
	// （角色→材料→金库）因此仍然是两边共同的约定。
	err = tx.QueryRow(ctx, dbx.PGOnly("锁定账号金库角色行").Lite(`SELECT id,account_id,wire_id,name,profession,create_request,config_version,state,created_at FROM characters WHERE account_id=?1 AND id=?2 AND deleted_at IS NULL`), account, character).Scan(&role.ID, &role.AccountID, &role.WireID, &role.Name, &role.Profession, &role.Request, &role.ConfigVersion, &role.State, &role.CreatedAt)
	if err != nil {
		return role, materials, vault, false, err
	}
	if role.ConfigVersion != version {
		return role, materials, vault, false, fmt.Errorf("账号金库角色配置版本不匹配")
	}
	if _, err = tx.Exec(ctx, dbx.Portable(`INSERT INTO account_material_storage(account_id) VALUES($1) ON CONFLICT DO NOTHING`).Op("开通共享材料仓"), account); err != nil {
		return role, materials, vault, false, err
	}
	if err = tx.QueryRow(ctx, dbx.PGOnly("锁定共享材料行").Lite(`SELECT counts FROM account_material_storage WHERE account_id=?1`), account).Scan(&materials); err != nil {
		return role, materials, vault, false, err
	}
	if _, err = tx.Exec(ctx, dbx.Portable(`INSERT INTO account_vaults(account_id) VALUES($1) ON CONFLICT DO NOTHING`).Op("开通账号金库"), account); err != nil {
		return role, materials, vault, false, err
	}
	if err = tx.QueryRow(ctx, dbx.PGOnly("锁定账号金库行").Lite(`SELECT slots,gold,items FROM account_vaults WHERE account_id=?1`), account).Scan(&vault.Slots, &vault.Gold, &vault.Items); err != nil {
		return role, materials, vault, false, err
	}
	var priorCharacter int64
	var priorOperation uint16
	err = tx.QueryRow(ctx, dbx.Portable(`SELECT character_id,operation FROM account_vault_events WHERE account_id=$1 AND event_key=$2`).
		Op("查账号金库操作流水"), account, key).Scan(&priorCharacter, &priorOperation)
	if err == nil {
		if priorCharacter != character || priorOperation != operation {
			return role, materials, vault, false, fmt.Errorf("账号金库请求流水冲突")
		}
		return role, materials, vault, false, tx.Commit(ctx)
	}
	if !errors.Is(err, dbx.ErrNoRows) {
		return role, materials, vault, false, err
	}
	state, updated, next, err := apply(role, materials, vault)
	if err != nil {
		return role, materials, vault, false, err
	}
	var fields map[string]json.RawMessage
	var counts map[string]json.RawMessage
	var items []json.RawMessage
	if json.Unmarshal(state, &fields) != nil || fields == nil || json.Unmarshal(updated, &counts) != nil || counts == nil || json.Unmarshal(next.Items, &items) != nil || items == nil || next.Slots%8 != 0 || next.Slots > 320 || next.Gold > 800000000 || (next.Slots == 0 && (next.Gold != 0 || len(items) != 0)) {
		return role, materials, vault, false, fmt.Errorf("账号金库事务生成了无效存档")
	}
	if _, err = tx.Exec(ctx, dbx.Portable(`UPDATE characters SET state=$2 WHERE id=$1`).Op("保存账号金库角色存档"), character, state); err != nil {
		return role, materials, vault, false, err
	}
	// 两处 updated_at=now() 必须分叉：SQLite 的时间列是整数微秒，
	// 没有 now() 这个函数（服务端 SaveAccountMaterials / SaveAccountVault 同一写法）。
	if _, err = tx.Exec(ctx, dbx.PGOnly("保存共享材料仓").Lite(`UPDATE account_material_storage SET counts=?2,updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) WHERE account_id=?1`), account, updated); err != nil {
		return role, materials, vault, false, err
	}
	if _, err = tx.Exec(ctx, dbx.PGOnly("保存账号金库").Lite(`UPDATE account_vaults SET slots=?2,gold=?3,items=?4,updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) WHERE account_id=?1`), account, next.Slots, next.Gold, next.Items); err != nil {
		return role, materials, vault, false, err
	}
	if _, err = tx.Exec(ctx, dbx.Portable(`INSERT INTO account_vault_events(account_id,event_key,character_id,operation) VALUES($1,$2,$3,$4)`).Op("记录账号金库操作流水"), account, key, character, operation); err != nil {
		return role, materials, vault, false, err
	}
	if err = tx.Commit(ctx); err != nil {
		return role, materials, vault, false, err
	}
	role.State = state
	return role, updated, next, true, nil
}
