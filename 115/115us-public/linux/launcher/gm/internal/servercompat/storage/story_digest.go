package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"encoding/json"
	"fmt"
)

// AdvanceStoryDigest records the level at which the character finished the digest.
// The character row lock keeps concurrent reports from moving progress backwards.
func (s *Store) AdvanceStoryDigest(ctx context.Context, account, id int64, level uint32) (Character, bool, error) {
	var role Character
	tx, err := s.DB.Begin(ctx)
	if err != nil {
		return role, false, err
	}
	defer tx.Rollback(ctx)
	// SQLite 没有行锁，也不认 FOR UPDATE（语法错误）：写事务由 DSN 的 _txlock=immediate
	// 串行化（BEGIN IMMEDIATE），所以 SQLite 分支只删掉这一个词，谓词与投影一字不改。
	if err = tx.QueryRow(ctx, dbx.PGOnly("锁定角色行").Lite(`SELECT id,account_id,wire_id,name,profession,create_request,config_version,state,created_at FROM characters WHERE account_id=?1 AND id=?2 AND deleted_at IS NULL`), account, id).Scan(&role.ID, &role.AccountID, &role.WireID, &role.Name, &role.Profession, &role.Request, &role.ConfigVersion, &role.State, &role.CreatedAt); err != nil {
		return role, false, err
	}
	state, advanced, err := advanceStoryDigestState(role.State, level)
	if err != nil {
		return role, false, err
	}
	if advanced {
		if _, err = tx.Exec(ctx, dbx.Portable(`UPDATE characters SET state=$2 WHERE id=$1`).
			Op("保存剧情回顾进度"), id, state); err != nil {
			return role, false, err
		}
		role.State = state
	}
	if err = tx.Commit(ctx); err != nil {
		return role, false, err
	}
	if advanced {
	}
	return role, advanced, nil
}

func advanceStoryDigestState(raw json.RawMessage, level uint32) (json.RawMessage, bool, error) {
	var fields map[string]json.RawMessage
	if err := json.Unmarshal(raw, &fields); err != nil {
		return nil, false, err
	}
	if fields == nil {
		return nil, false, fmt.Errorf("character state is not an object")
	}
	var current uint32
	if value, ok := fields["story_digest_level"]; ok {
		if err := json.Unmarshal(value, &current); err != nil {
			return nil, false, err
		}
	}
	if level <= current {
		return raw, false, nil
	}
	fields["story_digest_level"], _ = json.Marshal(level)
	updated, err := json.Marshal(fields)
	return updated, err == nil, err
}
