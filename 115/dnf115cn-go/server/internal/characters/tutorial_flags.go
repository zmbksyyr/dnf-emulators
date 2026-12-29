package characters

import (
	"context"
	"encoding/binary"
	"fmt"
)

const CurrentClientTutorialFlagCount = 101

type TutorialFlagChange struct {
	Flag    byte
	Enabled bool
}

// DecodeTutorialFlag follows the current client's 16-byte CMD143 writer:
// reserved8, flag32, enabled8, ten reserved bytes.
func DecodeTutorialFlag(p []byte) (byte, bool, error) {
	if len(p) != 16 || p[0] != 0 {
		return 0, false, fmt.Errorf("invalid tutorial flag request")
	}
	flag := binary.LittleEndian.Uint32(p[1:5])
	if flag >= CurrentClientTutorialFlagCount || p[5] > 1 {
		return 0, false, fmt.Errorf("tutorial flag outside current client range")
	}
	for _, v := range p[6:] {
		if v != 0 {
			return 0, false, fmt.Errorf("unknown tutorial flag padding")
		}
	}
	return byte(flag), p[5] == 1, nil
}

func (s *Store) openTutorialFlags(ctx context.Context) error {
	_, err := s.db.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS tutorial_flags(
		character_id INTEGER NOT NULL,
		source TEXT NOT NULL,
		flag INTEGER NOT NULL CHECK(flag >= 0 AND flag < 101),
		PRIMARY KEY(character_id,source,flag)
	)`)
	return err
}

func (s *Store) TutorialFlags(ctx context.Context, role int64, source string) ([]byte, error) {
	if role < 1 || source == "" {
		return nil, fmt.Errorf("invalid tutorial flag owner")
	}
	if err := s.openTutorialFlags(ctx); err != nil {
		return nil, err
	}
	rows, err := s.db.QueryContext(ctx, "SELECT flag FROM tutorial_flags WHERE character_id=? AND source=? ORDER BY flag", role, source)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var flags []byte
	for rows.Next() {
		var flag int
		if err = rows.Scan(&flag); err != nil {
			return nil, err
		}
		if flag < 0 || flag >= CurrentClientTutorialFlagCount {
			return nil, fmt.Errorf("stored tutorial flag outside current client range")
		}
		flags = append(flags, byte(flag))
	}
	return flags, rows.Err()
}

func (s *Store) SetTutorialFlag(ctx context.Context, role int64, source string, flag byte, enabled bool) error {
	return s.SetTutorialFlags(ctx, role, source, []TutorialFlagChange{{Flag: flag, Enabled: enabled}})
}

// SetTutorialFlags applies an ordered capture stream as one transaction. This
// is used both by live CMD143 handling and by the auditable historical import.
func (s *Store) SetTutorialFlags(ctx context.Context, role int64, source string, changes []TutorialFlagChange) error {
	if role < 1 || source == "" || len(changes) == 0 {
		return fmt.Errorf("invalid tutorial flag state")
	}
	for _, change := range changes {
		if int(change.Flag) >= CurrentClientTutorialFlagCount {
			return fmt.Errorf("invalid tutorial flag state")
		}
	}
	if err := s.openTutorialFlags(ctx); err != nil {
		return err
	}
	tx, err := s.db.BeginTx(ctx, nil)
	if err != nil {
		return err
	}
	defer tx.Rollback()
	var exists int
	if err = tx.QueryRowContext(ctx, "SELECT count(*) FROM characters WHERE id=?", role).Scan(&exists); err != nil {
		return err
	}
	if exists != 1 {
		return fmt.Errorf("tutorial flag character absent")
	}
	for _, change := range changes {
		if change.Enabled {
			_, err = tx.ExecContext(ctx, "INSERT OR IGNORE INTO tutorial_flags(character_id,source,flag) VALUES(?,?,?)", role, source, change.Flag)
		} else {
			_, err = tx.ExecContext(ctx, "DELETE FROM tutorial_flags WHERE character_id=? AND source=? AND flag=?", role, source, change.Flag)
		}
		if err != nil {
			return err
		}
	}
	return tx.Commit()
}
