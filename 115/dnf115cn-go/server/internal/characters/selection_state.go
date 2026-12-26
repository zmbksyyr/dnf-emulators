package characters

import (
	"context"
	"database/sql"
	"errors"
	"fmt"
	"math"
	"time"
)

// OpenSelectionState creates the per-character story digest, UI guide and
// synopsis read tables mirrored from the CN 115 reference server.
func (s *Store) OpenSelectionState(ctx context.Context) error {
	for _, statement := range []string{
		`CREATE TABLE IF NOT EXISTS character_story_digest(
			character_id INTEGER PRIMARY KEY,
			last_level INTEGER NOT NULL,
			updated_at INTEGER NOT NULL
		)`,
		`CREATE TABLE IF NOT EXISTS character_ui_guide(
			character_id INTEGER NOT NULL,
			guide_index INTEGER NOT NULL,
			PRIMARY KEY(character_id, guide_index)
		)`,
		`CREATE TABLE IF NOT EXISTS character_read_synopsis(
			character_id INTEGER NOT NULL,
			synopsis_index INTEGER NOT NULL,
			PRIMARY KEY(character_id, synopsis_index)
		)`,
	} {
		if _, err := s.db.ExecContext(ctx, statement); err != nil {
			return err
		}
	}
	return nil
}

// StoryDigestLevel mirrors SqliteStoryDigestStore.Read: absent rows restore 0.
func (s *Store) StoryDigestLevel(ctx context.Context, role int64) (uint32, error) {
	if role < 1 {
		return 0, fmt.Errorf("invalid story digest owner")
	}
	if err := s.OpenSelectionState(ctx); err != nil {
		return 0, err
	}
	var level int64
	err := s.db.QueryRowContext(ctx, "SELECT last_level FROM character_story_digest WHERE character_id=?", role).Scan(&level)
	if errors.Is(err, sql.ErrNoRows) {
		return 0, nil
	}
	if err != nil {
		return 0, err
	}
	if level < 0 || level > math.MaxUint32 {
		return 0, fmt.Errorf("stored story digest level outside range")
	}
	return uint32(level), nil
}

// AcceptStoryDigest mirrors SqliteStoryDigestStore.Accept: it records the
// character's current level as the accepted story digest level, keeps the
// maximum, and returns the stored level.
func (s *Store) AcceptStoryDigest(ctx context.Context, role int64) (uint32, error) {
	if role < 1 {
		return 0, fmt.Errorf("invalid story digest owner")
	}
	if err := s.OpenSelectionState(ctx); err != nil {
		return 0, err
	}
	tx, err := s.db.BeginTx(ctx, nil)
	if err != nil {
		return 0, err
	}
	defer tx.Rollback()
	var characterLevel int64
	if err = tx.QueryRowContext(ctx, "SELECT level FROM characters WHERE id=?", role).Scan(&characterLevel); err != nil {
		if errors.Is(err, sql.ErrNoRows) {
			return 0, fmt.Errorf("story digest character absent")
		}
		return 0, err
	}
	if characterLevel < 0 || characterLevel > math.MaxUint32 {
		return 0, fmt.Errorf("character level outside story digest range")
	}
	now := time.Now().Unix()
	var stored int64
	err = tx.QueryRowContext(ctx, "SELECT last_level FROM character_story_digest WHERE character_id=?", role).Scan(&stored)
	switch {
	case errors.Is(err, sql.ErrNoRows):
		if _, err = tx.ExecContext(ctx, "INSERT INTO character_story_digest(character_id,last_level,updated_at) VALUES(?,?,?)", role, characterLevel, now); err != nil {
			return 0, err
		}
		stored = characterLevel
	case err != nil:
		return 0, err
	default:
		if stored < 0 || stored > math.MaxUint32 {
			return 0, fmt.Errorf("stored story digest level outside range")
		}
		if characterLevel > stored {
			if _, err = tx.ExecContext(ctx, "UPDATE character_story_digest SET last_level=?,updated_at=? WHERE character_id=?", characterLevel, now, role); err != nil {
				return 0, err
			}
			stored = characterLevel
		}
	}
	if err = tx.Commit(); err != nil {
		return 0, err
	}
	return uint32(stored), nil
}

// CompleteUIGuide mirrors SqliteUiGuideStore.Complete: returns true only when
// the character row exists so the insert/upsert affects one row.
func (s *Store) CompleteUIGuide(ctx context.Context, role int64, guide byte) (bool, error) {
	if role < 1 || guide > 127 {
		return false, nil
	}
	if err := s.OpenSelectionState(ctx); err != nil {
		return false, err
	}
	result, err := s.db.ExecContext(ctx, `INSERT INTO character_ui_guide(character_id,guide_index)
		SELECT id,? FROM characters WHERE id=?
		ON CONFLICT(character_id,guide_index) DO UPDATE SET guide_index=excluded.guide_index`, int(guide), role)
	if err != nil {
		return false, err
	}
	affected, err := result.RowsAffected()
	if err != nil {
		return false, err
	}
	return affected == 1, nil
}

// UIGuides mirrors SqliteUiGuideStore.Read.
func (s *Store) UIGuides(ctx context.Context, role int64) ([]byte, error) {
	if role < 1 {
		return nil, fmt.Errorf("invalid ui guide owner")
	}
	if err := s.OpenSelectionState(ctx); err != nil {
		return nil, err
	}
	rows, err := s.db.QueryContext(ctx, "SELECT guide_index FROM character_ui_guide WHERE character_id=? ORDER BY guide_index", role)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var guides []byte
	for rows.Next() {
		var guide int
		if err = rows.Scan(&guide); err != nil {
			return nil, err
		}
		if guide < 0 || guide > 127 {
			return nil, fmt.Errorf("stored ui guide outside range")
		}
		guides = append(guides, byte(guide))
	}
	return guides, rows.Err()
}

// MarkSynopsisRead mirrors SqliteSynopsisStore.MarkRead.
func (s *Store) MarkSynopsisRead(ctx context.Context, role int64, synopsis int32) (bool, error) {
	if role < 1 || synopsis < 0 {
		return false, nil
	}
	if err := s.OpenSelectionState(ctx); err != nil {
		return false, err
	}
	result, err := s.db.ExecContext(ctx, `INSERT INTO character_read_synopsis(character_id,synopsis_index)
		SELECT id,? FROM characters WHERE id=?
		ON CONFLICT(character_id,synopsis_index) DO UPDATE SET synopsis_index=excluded.synopsis_index`, int64(synopsis), role)
	if err != nil {
		return false, err
	}
	affected, err := result.RowsAffected()
	if err != nil {
		return false, err
	}
	return affected == 1, nil
}

// ReadSynopses mirrors SqliteSynopsisStore.Read.
func (s *Store) ReadSynopses(ctx context.Context, role int64) ([]int32, error) {
	if role < 1 {
		return nil, fmt.Errorf("invalid synopsis owner")
	}
	if err := s.OpenSelectionState(ctx); err != nil {
		return nil, err
	}
	rows, err := s.db.QueryContext(ctx, "SELECT synopsis_index FROM character_read_synopsis WHERE character_id=? ORDER BY synopsis_index", role)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var ids []int32
	for rows.Next() {
		var id int64
		if err = rows.Scan(&id); err != nil {
			return nil, err
		}
		if id < 0 || id > math.MaxInt32 {
			return nil, fmt.Errorf("stored synopsis index outside range")
		}
		ids = append(ids, int32(id))
	}
	return ids, rows.Err()
}
