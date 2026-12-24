package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"encoding/json"
	"errors"
)

type VaultState struct {
	Slots         uint16
	Items         json.RawMessage
	ConfigVersion string
}

func (s *Store) MigrateVault(ctx context.Context) error {
	// SQLite 档没有「逐域建表/加列」这一步：character_vaults /
	// character_secondary_vaults 由服务端的 SQLite 迁移一次建全
	// （见 Store.Migrate 的注释），所以这里无事可做。
	return nil
}

// 表名只取自固定容器映射；缺省保持金库 1，旧调用和旧存档均不迁移。
func personalVaultTable(space []byte) (string, error) {
	if len(space) == 0 || (len(space) == 1 && space[0] == 2) {
		return "character_vaults", nil
	}
	if len(space) == 1 && space[0] == 45 {
		return "character_secondary_vaults", nil
	}
	return "", errors.New("个人金库容器无效")
}

// Initialization inserts only absent state; reconnect never resets stored items.
func (s *Store) LoadVault(ctx context.Context, account, id int64, initial uint16, version string, space ...byte) (VaultState, error) {
	var v VaultState
	table, e := personalVaultTable(space)
	if e != nil {
		return v, e
	}
	if initial == 0 || len(version) != 64 {
		return v, errors.New("invalid vault source")
	}
	// 这条 INSERT ... SELECT ... ON CONFLICT DO NOTHING 在两个引擎逐字可用
	// （服务端的 EnsurePrimaryVault / EnsureSecondaryVault 就是同一形状），
	// 只是占位符写法不同，所以用 Portable。
	_, e = s.DB.Exec(ctx, dbx.Portable(`INSERT INTO `+table+`(character_id,slots,config_version)
      SELECT id,$3,$4 FROM characters WHERE id=$2 AND account_id=$1 AND deleted_at IS NULL ON CONFLICT DO NOTHING`).
		Op("开通个人金库"), account, id, initial, version)
	if e != nil {
		return v, e
	}
	// items 在 SQLite 侧是 BLOB、在 PG 侧是 jsonb，两个方向都由 []byte 收进
	// json.RawMessage，不需要额外转换，所以这条读取两个引擎同文。
	e = s.DB.QueryRow(ctx, dbx.Portable(`SELECT v.slots,v.items,v.config_version FROM `+table+` v JOIN characters c ON c.id=v.character_id WHERE c.id=$2 AND c.account_id=$1 AND c.deleted_at IS NULL`).
		Op("读取个人金库"), account, id).Scan(&v.Slots, &v.Items, &v.ConfigVersion)
	return v, e
}

// CommitVaultMove performs an atomic character bag + vault state modification
// under row locks on characters and character_vaults.
func (s *Store) CommitVaultMove(ctx context.Context, account, id int64,
	apply func(role Character, vault VaultState) (newRoleState json.RawMessage, newVaultItems json.RawMessage, err error), space ...byte) (Character, VaultState, error) {
	var role Character
	var vault VaultState
	table, e := personalVaultTable(space)
	if e != nil {
		return role, vault, e
	}
	if apply == nil {
		return role, vault, errors.New("nil vault move apply function")
	}
	tx, e := s.DB.Begin(ctx)
	if e != nil {
		return role, vault, e
	}
	defer tx.Rollback(ctx)

	// FOR UPDATE 在 SQLite 没有对应语法：写事务由 DSN 的 _txlock=immediate 串行化
	// （BEGIN IMMEDIATE），所以 SQLite 分支整句删掉这个词，谓词与投影一字不改。
	e = tx.QueryRow(ctx, dbx.PGOnly("锁定金库角色行").Lite(`SELECT id,account_id,wire_id,name,profession,create_request,config_version,state,created_at FROM characters WHERE account_id=?1 AND id=?2 AND deleted_at IS NULL`), account, id).Scan(&role.ID, &role.AccountID, &role.WireID, &role.Name, &role.Profession, &role.Request, &role.ConfigVersion, &role.State, &role.CreatedAt)
	if e != nil {
		return role, vault, e
	}

	// 同上：这一句去掉 FOR UPDATE，其余逐字不变。
	e = tx.QueryRow(ctx, dbx.PGOnly("锁定个人金库行").Lite(`SELECT slots, items, config_version FROM `+table+` WHERE character_id=?1`), id).Scan(&vault.Slots, &vault.Items, &vault.ConfigVersion)
	if e != nil {
		return role, vault, e
	}

	newRoleState, newVaultItems, e := apply(role, vault)
	if e != nil {
		return role, vault, e
	}
	if !json.Valid(newRoleState) || !json.Valid(newVaultItems) {
		return role, vault, errors.New("invalid JSON state in vault move")
	}

	_, e = tx.Exec(ctx, dbx.Portable(`UPDATE characters SET state=$2 WHERE id=$1`).Op("保存金库角色存档"), id, newRoleState)
	if e != nil {
		return role, vault, e
	}
	// updated_at=now() 必须分叉：SQLite 的时间列是整数微秒，没有 now() 函数
	// （服务端 SavePrimaryVaultItems / SaveSecondaryVaultItems 是同一写法）。
	_, e = tx.Exec(ctx, dbx.PGOnly("保存个人金库物品").Lite(`UPDATE `+table+` SET items=?2, updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) WHERE character_id=?1`), id, newVaultItems)
	if e != nil {
		return role, vault, e
	}

	if e = tx.Commit(ctx); e != nil {
		return role, vault, e
	}

	role.State = newRoleState
	vault.Items = newVaultItems
	return role, vault, nil
}
