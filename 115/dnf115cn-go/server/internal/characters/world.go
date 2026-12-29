package characters

import (
	"context"
	"database/sql"
	"encoding/json"
	"fmt"
)

type Position struct {
	Town, Area uint32
	X, Y       uint16
	Return     *Position `json:",omitempty"`
}

func (s *Store) OpenWorld(ctx context.Context) error {
	_, e := s.db.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS world_positions(character_id INTEGER PRIMARY KEY,source TEXT NOT NULL,position TEXT NOT NULL)`)
	return e
}
func (s *Store) LoadPosition(ctx context.Context, id int64, source string, spawn Position) (Position, error) {
	var checksum, raw string
	e := s.db.QueryRowContext(ctx, "SELECT source,position FROM world_positions WHERE character_id=?", id).Scan(&checksum, &raw)
	if e == sql.ErrNoRows {
		return spawn, nil
	}
	if e != nil {
		return spawn, e
	}
	if checksum != source {
		return spawn, fmt.Errorf("world source mismatch")
	}
	var p Position
	e = json.Unmarshal([]byte(raw), &p)
	return p, e
}
func (s *Store) SavePosition(ctx context.Context, id int64, source string, p Position) error {
	b, e := json.Marshal(p)
	if e != nil {
		return e
	}
	r, e := s.db.ExecContext(ctx, `INSERT INTO world_positions VALUES(?,?,?) ON CONFLICT(character_id) DO UPDATE SET position=excluded.position WHERE world_positions.source=excluded.source`, id, source, string(b))
	if e != nil {
		return e
	}
	n, e := r.RowsAffected()
	if e == nil && n != 1 {
		return fmt.Errorf("world source mismatch")
	}
	return e
}
