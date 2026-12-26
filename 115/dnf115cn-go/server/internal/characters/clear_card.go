package characters

import (
	"context"
	"fmt"
)

func (s *Store) FreezeClearCard(ctx context.Context, role int64, run, source string, proposed uint32) (uint32, error) {
	if role <= 0 || run == "" || source == "" {
		return 0, fmt.Errorf("clear card owner missing")
	}
	if _, e := s.db.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS clear_card_plans(character_id INTEGER NOT NULL,run TEXT NOT NULL,source TEXT NOT NULL,template INTEGER NOT NULL,PRIMARY KEY(character_id,run))`); e != nil {
		return 0, e
	}
	if _, e := s.db.ExecContext(ctx, "INSERT OR IGNORE INTO clear_card_plans VALUES(?,?,?,?)", role, run, source, proposed); e != nil {
		return 0, e
	}
	var saved uint32
	var src string
	e := s.db.QueryRowContext(ctx, "SELECT source,template FROM clear_card_plans WHERE character_id=? AND run=?", role, run).Scan(&src, &saved)
	if e != nil {
		return 0, e
	}
	if src != source {
		return 0, fmt.Errorf("clear card source mismatch")
	}
	return saved, nil
}

func (s *Store) FreezeClearCardGold(ctx context.Context, role int64, run, source string, proposed uint32) (uint32, error) {
	if role <= 0 || run == "" || source == "" || proposed == 0 {
		return 0, fmt.Errorf("clear card gold owner missing")
	}
	if _, e := s.db.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS clear_card_gold_plans(character_id INTEGER NOT NULL,run TEXT NOT NULL,source TEXT NOT NULL,gold INTEGER NOT NULL,PRIMARY KEY(character_id,run))`); e != nil {
		return 0, e
	}
	if _, e := s.db.ExecContext(ctx, "INSERT OR IGNORE INTO clear_card_gold_plans VALUES(?,?,?,?)", role, run, source, proposed); e != nil {
		return 0, e
	}
	var saved uint32
	var src string
	e := s.db.QueryRowContext(ctx, "SELECT source,gold FROM clear_card_gold_plans WHERE character_id=? AND run=?", role, run).Scan(&src, &saved)
	if e != nil {
		return 0, e
	}
	if src != source || saved == 0 {
		return 0, fmt.Errorf("clear card gold source mismatch")
	}
	return saved, nil
}
