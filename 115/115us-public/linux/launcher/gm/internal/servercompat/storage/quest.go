package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"encoding/json"
	"errors"
	"fmt"
)

type QuestState struct {
	ID            uint16 `json:"id"`
	Status        string `json:"status"`
	Progress      uint32 `json:"progress"`
	ConfigVersion string `json:"config_version"`
	ProgressModel string `json:"progress_model"`
}

func (s *Store) MigrateQuests(ctx context.Context) error {
	// SQLite 档没有「逐域建表/加列」这一步：schema 由服务端的 SQLite 迁移一次建全
	// （见 Store.Migrate 的注释），所以这里无事可做。
	return nil
}
func (s *Store) AcceptQuest(ctx context.Context, account, characterID int64, qid uint16, version string, minLevel, maxLevel uint32, prerequisites []uint32, initial uint32, model string) (QuestState, error) {
	var groups [][]uint32
	if len(prerequisites) > 0 {
		groups = [][]uint32{prerequisites}
	}
	return s.AcceptQuestGroups(ctx, account, characterID, qid, version, minLevel, maxLevel, groups, initial, model)
}

// AcceptQuestGroups checks alternative prerequisite sections while holding the
// character row lock. Each group requires every quest in that group.
func (s *Store) AcceptQuestGroups(ctx context.Context, account, characterID int64, qid uint16, version string, minLevel, maxLevel uint32, groups [][]uint32, initial uint32, model string) (QuestState, error) {
	out := QuestState{ID: qid, Status: "accepted", ConfigVersion: version, Progress: initial, ProgressModel: model}
	if qid == 0 || qid == 65535 || len(version) != 64 || model == "" || model == "legacy-zero" {
		return out, errors.New("invalid quest")
	}
	tx, e := s.DB.Begin(ctx)
	if e != nil {
		return out, e
	}
	defer tx.Rollback(ctx)
	var raw []byte
	// FOR UPDATE 在 SQLite 里没有对应语法：写事务由 DSN 的 _txlock=immediate（BEGIN IMMEDIATE）
	// 全局串行化，所以 SQLite 分支只删掉这个词，谓词、投影与 ?N 编号都不变
	// （服务端 sqlite/queries/quests.sql 的 LockOwnedCharacterState 同一条口径）。
	if e = tx.QueryRow(ctx, dbx.PGOnly("独占读角色状态").Lite(`SELECT state FROM characters WHERE id=?2 AND account_id=?1`), account, characterID).Scan(&raw); e != nil {
		return out, e
	}
	var state struct {
		Level uint32 `json:"level"`
	}
	if e = json.Unmarshal(raw, &state); e != nil {
		return out, e
	}
	if state.Level < minLevel || state.Level > maxLevel {
		return out, errors.New("quest level condition not met")
	}
	e = tx.QueryRow(ctx, dbx.Portable(`SELECT status,progress,config_version,progress_model FROM character_quests WHERE character_id=$1 AND quest_id=$2`).
		Op("读取已接受任务"), characterID, qid).Scan(&out.Status, &out.Progress, &out.ConfigVersion, &out.ProgressModel)
	if e == nil {
		if out.Status != "accepted" || out.ConfigVersion != version || out.ProgressModel != model {
			return out, errors.New("quest is completed or requires configuration migration")
		}
		return out, tx.Commit(ctx)
	}
	if !errors.Is(e, dbx.ErrNoRows) {
		return out, e
	}
	if len(groups) > 0 {
		matched := false
		for _, group := range groups {
			if len(group) == 0 {
				return out, errors.New("empty prerequisite group")
			}
			complete := true
			for _, pre := range group {
				var done bool
				if e = tx.QueryRow(ctx, dbx.Portable(`SELECT EXISTS(SELECT 1 FROM character_quests WHERE character_id=$1 AND quest_id=$2 AND status='completed')`).
					Op("校验前置任务"), characterID, pre).Scan(&done); e != nil {
					return out, e
				}
				if !done {
					complete = false
					break
				}
			}
			if complete {
				matched = true
				break
			}
		}
		if !matched {
			return out, fmt.Errorf("quest prerequisite alternatives incomplete")
		}
	}
	_, e = tx.Exec(ctx, dbx.Portable(`INSERT INTO character_quests(character_id,quest_id,status,config_version,progress,progress_model) VALUES($1,$2,'accepted',$3,$4,$5)`).
		Op("接受任务"), characterID, qid, version, initial, model)
	if e != nil {
		return out, e
	}
	return out, tx.Commit(ctx)
}
func (s *Store) AbandonQuest(ctx context.Context, account, characterID int64, qid uint16) error {
	// SQLite 不支持 DELETE ... USING，所以把 USING characters c 的连接条件改写成同一份
	// 归属判定的相关 EXISTS：PG 的 `q.character_id=c.id AND c.id=$2` 收进外层的
	// character_id 条件，`c.account_id=$1` 留在 EXISTS 里。谓词、行数语义（必须正好 1 行）
	// 都不变 —— 服务端 sqlite/queries/quests.sql 的 AbandonQuest 就是这么改的。
	tag, e := s.DB.Exec(ctx, dbx.PGOnly("放弃任务").Lite(`DELETE FROM character_quests WHERE character_id=?2 AND quest_id=?3 AND status='accepted'
 AND EXISTS(SELECT 1 FROM characters c WHERE c.id=character_quests.character_id AND c.account_id=?1)`), account, characterID, qid)
	if e != nil {
		return e
	}
	if tag.RowsAffected() != 1 {
		return errors.New("quest is not active for this character")
	}
	return nil
}

// ClearQuests marks the given story quests as already completed for the
// character, without ever touching rows that exist (a quest the player truly
// has in progress or finished keeps its state). Rows are auditable and
// precisely reversible through progress_model='odyssey-skip-v1'; the call is
// idempotent, so repeated logins only fill the gaps.
func (s *Store) ClearQuests(ctx context.Context, account, characterID int64, version string, ids []uint16) (int, error) {
	if len(ids) == 0 {
		return 0, nil
	}
	if len(version) != 64 {
		return 0, errors.New("invalid quest config version")
	}
	// SQLite 既没有数组类型也没有 unnest：服务端的做法是把 id 列表当 JSON 数组文本传进来，
	// 用 json_each 展开（sqlite/queries/quests.sql 的 ClearQuests，设计文档 D9/D27）。
	// 元素再 CAST 回整数：json_each 的 value 在 JSON 里是数字，但列是 INTEGER。
	idsJSON, err := json.Marshal(ids)
	if err != nil {
		return 0, err
	}
	idsArg := string(idsJSON)
	tag, e := s.DB.Exec(ctx, dbx.PGOnly("整理剧情任务（补记为已完成）").Lite(`INSERT INTO character_quests(character_id,quest_id,status,config_version,progress,progress_model)
SELECT c.id, CAST(j.value AS INTEGER), 'completed', ?3, 0, 'odyssey-skip-v1'
FROM json_each(CAST(?2 AS TEXT)) j
JOIN characters c ON c.id=?1 AND c.account_id=?4 AND c.deleted_at IS NULL
ON CONFLICT (character_id, quest_id) DO NOTHING`), characterID, idsArg, version, account)
	if e != nil {
		return 0, e
	}
	return int(tag.RowsAffected()), nil
}
