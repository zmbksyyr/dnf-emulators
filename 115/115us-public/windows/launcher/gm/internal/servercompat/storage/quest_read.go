package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"encoding/json"
	"errors"
	"fmt"
)

func (s *Store) Quests(ctx context.Context, account, id int64) ([]QuestState, error) {
	var owned bool
	if e := s.DB.QueryRow(ctx, dbx.Portable(`SELECT EXISTS(SELECT 1 FROM characters WHERE account_id=$1 AND id=$2)`).
		Op("校验角色归属"), account, id).Scan(&owned); e != nil {
		return nil, e
	}
	if !owned {
		return nil, errors.New("character is not owned")
	}
	rows, e := s.DB.Query(ctx, dbx.Portable(`SELECT quest_id,status,progress,config_version,progress_model FROM character_quests WHERE character_id=$1 ORDER BY quest_id`).
		Op("读取任务列表"), id)
	if e != nil {
		return nil, e
	}
	defer rows.Close()
	out := []QuestState{}
	for rows.Next() {
		var q QuestState
		if e = rows.Scan(&q.ID, &q.Status, &q.Progress, &q.ConfigVersion, &q.ProgressModel); e != nil {
			return nil, e
		}
		out = append(out, q)
	}
	return out, rows.Err()
}

// Repair only the accepted, zero-valued records produced by the initial
// incomplete codec. A persisted before/after audit and compare-and-swap keep
// this operation idempotent and prevent overwriting newer objective progress.
func (s *Store) RepairLegacyQuest(ctx context.Context, account, id int64, before QuestState, initial uint32, model string) error {
	if before.Status != "accepted" || before.Progress != 0 || before.ProgressModel != "legacy-zero" || initial == 0 || model == "legacy-zero" || model == "" {
		return errors.New("not an eligible legacy quest")
	}
	tx, e := s.DB.Begin(ctx)
	if e != nil {
		return e
	}
	defer tx.Rollback(ctx)
	after := before
	after.Progress = initial
	after.ProgressModel = model
	oldJSON, _ := json.Marshal(before)
	newJSON, _ := json.Marshal(after)
	// UPDATE ... FROM 是 SQLite 3.33+ 支持的语法，所以这里保留 PG 的连接写法，只把
	// 目标表的别名写成 `AS q`：SQLite 的 qualified-table-name 要求别名前必须有 AS，
	// 不写就是语法错误（实测 near "q": syntax error）。谓词、CAS 条件一字未改 ——
	// 服务端 sqlite/queries/quests.sql 把它改写成相关 EXISTS 是为了绕开 sqlc 的 SQLite
	// 语法解析器（它不认 UPDATE ... FROM），运行期的 SQLite 本身认得这条语句。
	tag, e := tx.Exec(ctx, dbx.PGOnly("修复旧版任务进度").Lite(`UPDATE character_quests AS q SET progress=?4,progress_model=?5 FROM characters c
      WHERE q.character_id=c.id AND c.account_id=?1 AND c.id=?2 AND q.quest_id=?3
      AND q.status='accepted' AND q.progress=0 AND q.progress_model='legacy-zero' AND q.config_version=?6`), account, id, before.ID, initial, model, before.ConfigVersion)
	if e != nil {
		return e
	}
	if tag.RowsAffected() != 1 {
		return fmt.Errorf("legacy quest changed; repair refused")
	}
	// before_state/after_state 在 SQLite 里是 BLOB（带 json_valid 约束），JSON 参数照原样
	// 以 []byte 传入，两边都不套 CAST(... AS TEXT)：套了参数会变成字符串，
	// database/sql 就无法把它扫回 json.RawMessage（服务端 core.sql 的 D14/D24）。
	_, e = tx.Exec(ctx, dbx.Portable(`INSERT INTO character_quest_repairs(character_id,quest_id,reason,before_state,after_state) VALUES($1,$2,'initial-zero-false-completion',$3,$4)`).
		Op("记录旧版任务修复审计"), id, before.ID, oldJSON, newJSON)
	if e != nil {
		return e
	}
	return tx.Commit(ctx)
}
