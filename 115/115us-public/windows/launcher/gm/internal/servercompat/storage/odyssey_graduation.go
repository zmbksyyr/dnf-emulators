package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"encoding/json"
	"fmt"
)

// 登录阶段同时保存毕业标记与源任务整理，不修改建号原始请求，不发任务奖励。
func (s *Store) GraduateOdyssey(ctx context.Context, account, id int64, version string, apply func(Character) (json.RawMessage, []uint32, error)) (Character, bool, error) {
	var role Character
	tx, err := s.DB.Begin(ctx)
	if err != nil {
		return role, false, err
	}
	defer tx.Rollback(ctx)
	// FOR UPDATE 删词：SQLite 没有行锁，整段毕业流程的独占由 DSN 的 _txlock=immediate
	// （BEGIN IMMEDIATE）串行化，谓词与投影一字不改（服务端 sqlite/queries/quests.sql
	// 的 LockOwnedCharacterIncludingDeleted 同一口径）。
	err = tx.QueryRow(ctx, dbx.PGOnly("独占读角色行").Lite(`SELECT id,account_id,wire_id,name,profession,create_request,config_version,state,created_at FROM characters WHERE account_id=?1 AND id=?2 AND deleted_at IS NULL`), account, id).Scan(&role.ID, &role.AccountID, &role.WireID, &role.Name, &role.Profession, &role.Request, &role.ConfigVersion, &role.State, &role.CreatedAt)
	if err != nil {
		return role, false, err
	}
	if role.ConfigVersion != version {
		return role, false, fmt.Errorf("毕业角色来源不匹配")
	}
	var prior bool
	if err = tx.QueryRow(ctx, dbx.Portable(`SELECT EXISTS(SELECT 1 FROM character_events WHERE character_id=$1 AND event_key='odyssey-graduation-v1')`).
		Op("查询是否已毕业"), id).Scan(&prior); err != nil {
		return role, false, err
	}
	if prior {
		return role, false, tx.Commit(ctx)
	}
	var granted bool
	if err = tx.QueryRow(ctx, dbx.Portable(`SELECT EXISTS(SELECT 1 FROM character_events WHERE character_id=$1 AND event_key='odyssey-complete-reward-v1' AND config_version=$2)`).
		Op("查询毕业奖励是否已入包"), id, version).Scan(&granted); err != nil {
		return role, false, err
	}
	if !granted {
		return role, false, fmt.Errorf("毕业奖励尚未入包，保留后续毕业机会")
	}
	raw, quests, err := apply(role)
	if err != nil {
		return role, false, err
	}
	for _, q := range quests {
		if q == 0 || q >= 65535 {
			return role, false, fmt.Errorf("毕业任务编号无效")
		}
		// 两处 now() 都要换成整数微秒（SQLite 的时间列就是微秒，DDL 默认值与
		// 服务端 sqlite/queries/quests.sql 的时间表达式同一条）：VALUES 里的
		// completed_at 与 DO UPDATE 的 COALESCE(...,now()) 都保持 PG 的语义 ——
		// 已有完成时间就沿用，没有才补当前时间。
		// DO UPDATE ... WHERE 与 ON CONFLICT 在 SQLite 上可用（3.35+/原样），
		// RowsAffected 的语义也与 PG 一致（实测：版本相同 1 行、版本不同 0 行）。
		tag, updateErr := tx.Exec(ctx, dbx.PGOnly("标记毕业任务已完成").Lite(`INSERT INTO character_quests(character_id,quest_id,status,progress,config_version,progress_model,completed_at)
VALUES(?1,?2,'completed',0,?3,'odyssey-graduation-v1',(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)))
ON CONFLICT(character_id,quest_id) DO UPDATE SET status='completed',progress=0,completed_at=COALESCE(character_quests.completed_at,(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))) WHERE character_quests.config_version=EXCLUDED.config_version`), id, q, version)
		if updateErr != nil {
			return role, false, updateErr
		}
		if tag.RowsAffected() != 1 {
			return role, false, fmt.Errorf("毕业任务已有其他版本记录：%d", q)
		}
	}
	proof, err := json.Marshal(map[string]any{"completed_quests": quests, "previous_creation_mode": 2})
	if err != nil {
		return role, false, err
	}
	if _, err = tx.Exec(ctx, dbx.Portable(`UPDATE characters SET state=$2 WHERE id=$1`).
		Op("写入角色状态"), id, raw); err != nil {
		return role, false, err
	}
	// outcome 在 SQLite 里是 BLOB（json_valid 约束），JSON 参数保持 []byte 传入（D14/D24）。
	if _, err = tx.Exec(ctx, dbx.Portable(`INSERT INTO character_events(character_id,event_key,config_version,model,outcome) VALUES($1,'odyssey-graduation-v1',$2,'odyssey-graduation-v1',$3)`).
		Op("记录毕业事件"), id, version, proof); err != nil {
		return role, false, err
	}
	if err = tx.Commit(ctx); err != nil {
		return role, false, err
	}
	role.State = raw
	return role, true, nil
}
