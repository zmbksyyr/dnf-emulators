package database

import (
	"context"
	"dfolan/internal/database/sqlcgen"
	"encoding/json"
)

// ReadAdventure reads an existing account profile through an active owned
// character. Unlike LoadAdventure/PrepareAdventure, inspection cannot create
// a profile, advance its calendar, or change another player's stored state.
func (s *Store) ReadAdventure(ctx context.Context, account, character int64) (AccountAdventure, error) {
	row, err := s.queries.LoadAdventure(ctx, sqlcgen.LoadAdventureParams{AccountID: account, CharacterID: character})
	if err != nil {
		return AccountAdventure{}, storageError(err)
	}
	result := AccountAdventure{Name: row.Name, Level: uint32(row.Level), Experience: uint64(row.Experience), CreatedAt: row.CreatedAt}
	err = json.Unmarshal(row.Data, &result.Data)
	return result, err
}
