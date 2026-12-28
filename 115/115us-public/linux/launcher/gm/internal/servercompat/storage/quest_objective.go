package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"encoding/hex"
	"fmt"
)

func (s *Store) MigrateQuestObjectives(ctx context.Context) error {
	// SQLite 档没有「逐域建表/加列」这一步：schema 由服务端的 SQLite 迁移一次建全
	// （见 Store.Migrate 的注释），所以这里无事可做。
	return nil
}

// CompleteQuestObjective marks one accepted objective satisfied. The caller
// must have verified the source condition itself; this only owns the durable
// transition and refuses a quest that is not this character's accepted quest
// under the same source and progress model.
func (s *Store) CompleteQuestObjective(ctx context.Context, account, characterID int64, qid uint16, version, model string) (bool, error) {
	if qid == 0 || qid == 65535 || len(version) != 64 || model == "" {
		return false, fmt.Errorf("invalid quest objective completion")
	}
	// UPDATE ... FROM 在 SQLite 3.33+ 可用，所以保留 PG 的连接写法，只把目标表的别名
	// 写成 `AS q`：SQLite 的 qualified-table-name 要求别名前必须有 AS（不写就是
	// near "q": syntax error，实测）。谓词与 CAS 条件一字未改 —— 服务端
	// sqlite/queries/quests.sql 改写成相关 EXISTS 是为了绕开 sqlc 的 SQLite 解析器。
	tag, err := s.DB.Exec(ctx, dbx.PGOnly("完成任务目标").Lite(`UPDATE character_quests AS q SET progress=0 FROM characters c
 WHERE c.id=q.character_id AND c.account_id=?1 AND c.id=?2 AND c.deleted_at IS NULL
 AND q.quest_id=?3 AND q.status='accepted' AND q.config_version=?4 AND q.progress_model=?5 AND q.progress<>0`),
		account, characterID, qid, version, model)
	if err != nil {
		return false, err
	}
	return tag.RowsAffected() == 1, nil
}

// A server-owned run supplies the map and matching source objective IDs.
// A duplicate clear must not complete a newly accepted/reaccepted quest.
func (s *Store) RecordQuestMapClear(ctx context.Context, account, characterID int64, run string, mapID uint32, version, model string, matching []uint16) (bool, error) {
	seed, err := hex.DecodeString(run)
	if err != nil || len(seed) != 16 || mapID == 0 || len(version) != 64 || model == "" {
		return false, fmt.Errorf("invalid map clear evidence")
	}
	tx, err := s.DB.Begin(ctx)
	if err != nil {
		return false, err
	}
	defer tx.Rollback(ctx)
	var id int64
	// FOR UPDATE 删词：SQLite 没有行锁，独占由 BEGIN IMMEDIATE 承担（_txlock=immediate），
	// 谓词不变（服务端 sqlite/queries/quests.sql 的 LockOwnedCharacterState 同一口径）。
	if err = tx.QueryRow(ctx, dbx.PGOnly("独占读角色行").Lite(`SELECT id FROM characters WHERE account_id=?1 AND id=?2`), account, characterID).Scan(&id); err != nil {
		return false, err
	}
	tag, err := tx.Exec(ctx, dbx.Portable(`INSERT INTO character_map_clears(character_id,run_id,map_id,source_version) VALUES($1,$2,$3,$4) ON CONFLICT DO NOTHING`).
		Op("登记地图通关"), id, run, mapID, version)
	if err != nil {
		return false, err
	}
	if tag.RowsAffected() == 0 {
		return false, tx.Commit(ctx)
	}
	for _, qid := range matching {
		if qid == 0 || qid == 65535 {
			return false, fmt.Errorf("invalid quest identity")
		}
		_, err = tx.Exec(ctx, dbx.Portable(`UPDATE character_quests SET progress=0 WHERE character_id=$1 AND quest_id=$2 AND status='accepted' AND progress=1 AND config_version=$3 AND progress_model=$4`).
			Op("完成任务地图目标"), id, qid, version, model)
		if err != nil {
			return false, err
		}
	}
	return true, tx.Commit(ctx)
}
