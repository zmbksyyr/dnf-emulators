package characters

import (
	"context"
	"encoding/json"
	"fmt"
)

func (s *Store) FinishTutorial(ctx context.Context, role int64, source string, p Position) error {
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return e
	}
	defer tx.Rollback()
	var raw string
	if e = tx.QueryRowContext(ctx, "SELECT state_json FROM character_initial_state WHERE character_id=? AND source_sha256=?", role, source).Scan(&raw); e != nil {
		return e
	}
	var state InitialState
	if e = json.Unmarshal([]byte(raw), &state); e != nil {
		return e
	}
	if state.Source != source {
		return fmt.Errorf("tutorial source mismatch")
	}
	state.BirthStage = "complete"
	b, e := json.Marshal(state)
	if e != nil {
		return e
	}
	if _, e = tx.ExecContext(ctx, "UPDATE character_initial_state SET state_json=? WHERE character_id=?", string(b), role); e != nil {
		return e
	}
	if _, e = tx.ExecContext(ctx, "UPDATE tutorial_progress SET complete=1 WHERE character_id=? AND source=?", role, source); e != nil {
		return e
	}
	b, e = json.Marshal(p)
	if e != nil {
		return e
	}
	if _, e = tx.ExecContext(ctx, "INSERT INTO world_positions VALUES(?,?,?) ON CONFLICT(character_id) DO UPDATE SET source=excluded.source,position=excluded.position", role, source, string(b)); e != nil {
		return e
	}
	return tx.Commit()
}
