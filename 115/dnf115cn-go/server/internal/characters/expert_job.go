package characters

import (
	"context"
	"database/sql"
	"dnflocal/internal/catalog"
	"encoding/json"
	"fmt"
)

const expertStateTable = `CREATE TABLE IF NOT EXISTS expert_job_v121(character_id INTEGER PRIMARY KEY,kind INTEGER NOT NULL,source TEXT NOT NULL,state TEXT NOT NULL)`

func (s *Store) ExpertJob(ctx context.Context, role int64) (catalog.ExpertInitial, error) {
	var state catalog.ExpertInitial
	if _, e := s.db.ExecContext(ctx, expertStateTable); e != nil {
		return state, e
	}
	var raw string
	e := s.db.QueryRowContext(ctx, `SELECT state FROM expert_job_v121 WHERE character_id=?`, role).Scan(&raw)
	if e == sql.ErrNoRows {
		return state, nil
	}
	if e != nil {
		return state, e
	}
	e = json.Unmarshal([]byte(raw), &state)
	return state, e
}

func commitExpertJob(ctx context.Context, tx *sql.Tx, role int64, source string, state catalog.ExpertInitial) error {
	if state.Type < 1 || state.Type > 4 || state.Level == 0 {
		return fmt.Errorf("unsourced initial expert state")
	}
	if _, e := tx.ExecContext(ctx, expertStateTable); e != nil {
		return e
	}
	var existing int
	e := tx.QueryRowContext(ctx, `SELECT kind FROM expert_job_v121 WHERE character_id=?`, role).Scan(&existing)
	if e != nil && e != sql.ErrNoRows {
		return e
	}
	if existing != 0 {
		return fmt.Errorf("character already has an expert profession")
	}
	b, e := json.Marshal(state)
	if e != nil {
		return e
	}
	if _, e = tx.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS learned_skills(character_id INTEGER NOT NULL,tree INTEGER NOT NULL,skill INTEGER NOT NULL,level INTEGER NOT NULL,spent INTEGER NOT NULL,source TEXT NOT NULL,PRIMARY KEY(character_id,tree,skill))`); e != nil {
		return e
	}
	for tree := 0; tree < 2; tree++ {
		for _, sk := range state.Skills {
			var oldSource string
			var spent uint32
			err := tx.QueryRowContext(ctx, `SELECT source,spent FROM learned_skills WHERE character_id=? AND tree=? AND skill=?`, role, tree, sk.ID).Scan(&oldSource, &spent)
			if err != nil && err != sql.ErrNoRows {
				return err
			}
			if err == nil && (oldSource != source || spent != 0) {
				return fmt.Errorf("expert skill conflicts with existing ownership")
			}
			if _, e = tx.ExecContext(ctx, `INSERT INTO learned_skills VALUES(?,?,?,?,0,?) ON CONFLICT(character_id,tree,skill) DO UPDATE SET level=max(level,excluded.level) WHERE source=excluded.source AND spent=0`, role, tree, sk.ID, sk.Level, source); e != nil {
				return e
			}
		}
	}
	_, e = tx.ExecContext(ctx, `INSERT INTO expert_job_v121 VALUES(?,?,?,?) ON CONFLICT(character_id) DO UPDATE SET kind=excluded.kind,source=excluded.source,state=excluded.state`, role, state.Type, source, string(b))
	return e
}
