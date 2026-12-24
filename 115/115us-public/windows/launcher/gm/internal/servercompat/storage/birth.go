package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"fmt"
)

// Birth stages for a character's one-time starting route.
const (
	BirthPending  = 0 // created, has not entered its job tutorial
	BirthEntered  = 1 // inside the tutorial dungeon
	BirthReturned = 2 // tutorial finished, not yet settled in town
	BirthComplete = 3 // finished or intentionally skipped; ordinary play
)

// MigrateBirth 在 SQLite 档下无事可做：character_birth 由服务端的 SQLite 迁移建全，
// 「已存在的角色一律记成已完成」的回填也由服务端负责（见 Store.Migrate 的注释）。
func (s *Store) MigrateBirth(ctx context.Context) error {
	return nil
}

// BirthStage reports a character's starting-route stage. A character without
// a row is treated as complete: an absent row can only mean the character
// predates this table, and such a character must never be sent back through
// a starting route it already finished.
func (s *Store) BirthStage(ctx context.Context, account, id int64) (byte, uint32, error) {
	var stage int16
	var dungeon int64
	// 归属判定是普通 JOIN，两个引擎逐字可用（服务端 progression.sql 的 BirthStage）。
	e := s.DB.QueryRow(ctx, dbx.Portable(`SELECT b.stage,b.dungeon FROM character_birth b
 JOIN characters c ON c.id=b.character_id
 WHERE c.account_id=$1 AND c.id=$2 AND c.deleted_at IS NULL`).
		Op("读取角色出生流程状态"), account, id).Scan(&stage, &dungeon)
	if e != nil {
		var owned bool
		if q := s.DB.QueryRow(ctx, dbx.Portable(`SELECT EXISTS(SELECT 1 FROM characters WHERE account_id=$1 AND id=$2 AND deleted_at IS NULL)`).
			Op("检查角色是否属于该账号"), account, id).Scan(&owned); q != nil {
			return BirthComplete, 0, q
		}
		if !owned {
			return BirthComplete, 0, fmt.Errorf("starting route character is not owned")
		}
		return BirthComplete, 0, nil
	}
	return byte(stage), uint32(dungeon), nil
}

// StartBirth records a newly created character as owing its starting route.
func (s *Store) StartBirth(ctx context.Context, account, id int64) error {
	// 中间那段 `?3` 与 $3 编号一致，因此参数切片顺序不用动
	// （服务端 progression.sql 的 StartBirth 同一条语句）。
	tag, e := s.DB.Exec(ctx, dbx.Portable(`INSERT INTO character_birth(character_id,stage)
 SELECT id,$3 FROM characters WHERE account_id=$1 AND id=$2
 ON CONFLICT (character_id) DO NOTHING`).
		Op("登记角色出生流程"), account, id, BirthPending)
	if e == nil && tag.RowsAffected() != 1 {
		return fmt.Errorf("starting route already recorded")
	}
	return e
}

// AdvanceBirth moves a character's starting route forward. The transition is
// one-way and refuses to move backwards, so a reconnect or a replayed request
// can never send a character through its starting route a second time.
func (s *Store) AdvanceBirth(ctx context.Context, account, id int64, stage byte, dungeon uint32) (bool, error) {
	if stage > BirthComplete {
		return false, fmt.Errorf("invalid starting route stage")
	}
	// 三处分叉：UPDATE ... FROM 不是 SQLite 语法（sqlc 的 SQLite 解析器也直接拒绝），
	// 改写成同一 join、同一归属判定的相关 EXISTS；updated_at 是 TIMESTAMP 列，SQLite 侧
	// 存整数微秒；外层列一律带表名前缀（characters 也有 character_id 会歧义）。
	// PG 侧 FROM 里的 `c.id=$2` 蕴含 `b.character_id=$2`，所以 EXISTS 版本把它显式写成
	// `character_birth.character_id=?2`，命中的行集与 PG 完全一致
	// （服务端 progression.sql 的 AdvanceBirth）。
	tag, e := s.DB.Exec(ctx, dbx.PGOnly("推进角色出生流程").Lite(`UPDATE character_birth SET stage=?3,dungeon=?4,updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))
 WHERE EXISTS(SELECT 1 FROM characters c WHERE c.id=character_birth.character_id AND c.account_id=?1 AND c.id=?2
 AND c.deleted_at IS NULL)
 AND character_birth.character_id=?2 AND character_birth.stage<?3`), account, id, int16(stage), int64(dungeon))
	if e != nil {
		return false, e
	}
	return tag.RowsAffected() == 1, nil
}
