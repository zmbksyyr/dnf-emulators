package memory

import (
	"context"
	"strings"
	"time"

	"dnf90.local/gateway/internal/modules/dnf/repository"
	"dnf90.local/gateway/internal/platform/db"
)

var _ repository.AccountCreateIfAbsentWriter = (*memoryAccountStore)(nil)

// CreateIfAbsent inserts a missing account record. An existing record and its
// metadata are never modified, mirroring the MySQL create-if-absent contract.
func (s *memoryAccountStore) CreateIfAbsent(ctx context.Context, record repository.AccountRecord) (bool, error) {
	if err := ctxErr(ctx); err != nil {
		return false, err
	}
	accountID := strings.TrimSpace(record.AccountID)
	if accountID == "" {
		return false, db.ErrRecordKeyRequired
	}
	s.nameMu.Lock()
	defer s.nameMu.Unlock()
	if _, found, err := s.MemoryStore.Load(ctx, accountID); err != nil {
		return false, err
	} else if found {
		return false, nil
	}
	name := strings.TrimSpace(record.RepresentAccountName)
	if name != "" {
		for _, existing := range s.Snapshot(nil) {
			if strings.EqualFold(strings.TrimSpace(existing.RepresentAccountName), name) {
				return false, repository.ErrRepresentAccountNameExists
			}
		}
	}
	next := repository.CloneAccount(record)
	next.AccountID = accountID
	if next.State == "" {
		next.State = "active"
	}
	next.RepresentAccountName = name
	if next.CreatedAt.IsZero() {
		next.CreatedAt = next.UpdatedAt
	}
	if next.CreatedAt.IsZero() {
		next.CreatedAt = time.Now().UTC()
	}
	if next.UpdatedAt.IsZero() {
		next.UpdatedAt = next.CreatedAt
	}
	if err := s.MemoryStore.Save(ctx, next); err != nil {
		return false, err
	}
	return true, nil
}
