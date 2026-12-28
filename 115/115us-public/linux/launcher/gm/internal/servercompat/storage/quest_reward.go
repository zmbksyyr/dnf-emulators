package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"encoding/json"
	"fmt"
)

func (s *Store) MigrateQuestRewards(ctx context.Context) error {
	// SQLite 档没有「逐域建表/加列」这一步：schema 由服务端的 SQLite 迁移一次建全
	// （见 Store.Migrate 的注释），所以这里无事可做。
	return nil
}

type QuestRewardCommit struct {
	Character Character
	Receipt   json.RawMessage
	Applied   bool
}

func (s *Store) CommitQuestReward(ctx context.Context, account, id int64, qid uint16, version, progressModel, rewardModel string, apply func(Character) (json.RawMessage, json.RawMessage, error)) (QuestRewardCommit, error) {
	var out QuestRewardCommit
	if qid == 0 || qid == 65535 || len(version) != 64 || progressModel == "" || rewardModel == "" || apply == nil {
		return out, fmt.Errorf("invalid quest reward request")
	}
	tx, e := s.DB.Begin(ctx)
	if e != nil {
		return out, e
	}
	defer tx.Rollback(ctx)
	r := &out.Character
	// FOR UPDATE 全部删词：SQLite 没有行锁，两处「独占读」由 DSN 的 _txlock=immediate
	// （BEGIN IMMEDIATE）在同一写事务里串行化，谓词一字不改
	// （服务端 sqlite/queries/quests.sql 的 LockOwnedCharacterIncludingDeleted、LockQuest）。
	e = tx.QueryRow(ctx, dbx.PGOnly("独占读角色行").Lite(`SELECT id,account_id,wire_id,name,profession,create_request,config_version,state,created_at FROM characters WHERE account_id=?1 AND id=?2`), account, id).Scan(&r.ID, &r.AccountID, &r.WireID, &r.Name, &r.Profession, &r.Request, &r.ConfigVersion, &r.State, &r.CreatedAt)
	if e != nil {
		return out, e
	}
	if r.ConfigVersion != version {
		return out, fmt.Errorf("quest character source mismatch")
	}
	var q QuestState
	e = tx.QueryRow(ctx, dbx.PGOnly("独占读任务行").Lite(`SELECT status,progress,config_version,progress_model FROM character_quests WHERE character_id=?1 AND quest_id=?2`), id, qid).Scan(&q.Status, &q.Progress, &q.ConfigVersion, &q.ProgressModel)
	if e != nil {
		return out, e
	}
	if q.ConfigVersion != version || q.ProgressModel != progressModel || q.Progress != 0 {
		return out, fmt.Errorf("quest objective not ready under current source")
	}
	if q.Status == "completed" {
		e = tx.QueryRow(ctx, dbx.Portable(`SELECT receipt FROM character_quest_rewards WHERE character_id=$1 AND quest_id=$2 AND source_version=$3`).
			Op("读取任务奖励回执"), id, qid, version).Scan(&out.Receipt)
		if e != nil {
			return out, e
		}
		return out, tx.Commit(ctx)
	}
	if q.Status != "accepted" {
		return out, fmt.Errorf("quest is not accepted")
	}
	state, receipt, e := apply(*r)
	if e != nil {
		return out, e
	}
	if !json.Valid(state) || !json.Valid(receipt) {
		return out, fmt.Errorf("invalid quest reward JSON")
	}
	// receipt 在 SQLite 里是 BLOB（json_valid 约束），JSON 参数保持 []byte 原样传入，
	// 不套 CAST(... AS TEXT)：套了 database/sql 就扫不回 json.RawMessage（D14/D24）。
	if _, e = tx.Exec(ctx, dbx.Portable(`INSERT INTO character_quest_rewards(character_id,quest_id,source_version,model,receipt) VALUES($1,$2,$3,$4,$5)`).
		Op("记录任务奖励回执"), id, qid, version, rewardModel, receipt); e != nil {
		return out, e
	}
	if _, e = tx.Exec(ctx, dbx.Portable(`UPDATE characters SET state=$2 WHERE id=$1`).
		Op("写入角色状态"), id, state); e != nil {
		return out, e
	}
	// now() 是 PostgreSQL 专用：SQLite 的时间列是整数微秒，用 julianday 表达式
	// （DDL 默认值与服务端 sqlite/queries/quests.sql 的 CompleteRewardedQuest 同一条）。
	if _, e = tx.Exec(ctx, dbx.PGOnly("把任务标记为已完成").Lite(`UPDATE character_quests SET status='completed',completed_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) WHERE character_id=?1 AND quest_id=?2`), id, qid); e != nil {
		return out, e
	}
	if e = tx.Commit(ctx); e != nil {
		return out, e
	}
	r.State = state
	out.Receipt = receipt
	out.Applied = true
	return out, nil
}
