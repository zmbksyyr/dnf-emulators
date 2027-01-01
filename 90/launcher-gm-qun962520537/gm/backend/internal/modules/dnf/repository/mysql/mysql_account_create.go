package mysql

import (
	"context"
	"errors"
	"strings"

	mysqldriver "github.com/go-sql-driver/mysql"

	"dnf90.local/gateway/internal/modules/dnf/repository"
)

var _ repository.AccountCreateIfAbsentWriter = (*mysqlAccountStore)(nil)

// CreateIfAbsent inserts the account row and its metadata in one transaction.
// A duplicate primary key means another creator (for example the game server's
// login bootstrap) won the race: that row and all of its metadata are left
// untouched and the call reports created=false. This is deliberately a plain
// INSERT, not an upsert: an upsert would overwrite an existing account's
// metadata (including the wallet).
func (s *mysqlAccountStore) CreateIfAbsent(ctx context.Context, record repository.AccountRecord) (bool, error) {
	if ctx == nil {
		ctx = context.Background()
	}
	if err := ctx.Err(); err != nil {
		return false, err
	}
	id, err := requireRecordKey(repository.AccountKey, record, "account")
	if err != nil {
		return false, err
	}
	table, err := s.router.writeTable(mysqlAccountTable, id)
	if err != nil {
		return false, err
	}
	metadataTable, err := s.router.writeTable(mysqlAccountMetadataTable, id)
	if err != nil {
		return false, err
	}
	beginner, ok := s.router.db.(sqlTxBeginner)
	if !ok {
		return false, repository.ErrAccountCreationUnavailable
	}
	tx, err := beginner.BeginTx(ctx, nil)
	if err != nil {
		return false, err
	}
	database := sqlTransactionDB{tx: tx}
	updatedAt := timeOrNow(record.UpdatedAt, s.router.now)
	createdAt := record.CreatedAt
	if createdAt.IsZero() {
		createdAt = updatedAt
	}
	var representName any
	if trimmed := strings.TrimSpace(record.RepresentAccountName); trimmed != "" {
		representName = trimmed
	}
	columns := []string{"account_id", "state", mysqlAccountHonorColumn, mysqlAccountRepresentNameColumn, "created_at", "updated_at"}
	if _, err = database.ExecContext(ctx, buildInsert(table, columns), id, record.State, record.HonorExp, representName, sqlTime(createdAt), updatedAt); err != nil {
		var duplicate *mysqldriver.MySQLError
		if !errors.As(err, &duplicate) || duplicate.Number != 1062 {
			_ = tx.Rollback()
			return false, err
		}
		// Only "this account already exists" is an idempotent success; a unique
		// conflict on another column (represent name) keeps the original error.
		var existing string
		if checkErr := database.QueryRowContext(ctx, "SELECT account_id FROM "+table+" WHERE account_id = ? FOR UPDATE", id).Scan(&existing); checkErr != nil {
			_ = tx.Rollback()
			return false, errors.Join(err, checkErr)
		}
		_ = tx.Rollback()
		return false, nil
	}
	// Orphan metadata can exist when an operator cleanup removed the account row
	// but kept dnf_account_metadata. Only immutable bootstrap markers are written
	// here, so an existing value wins (INSERT IGNORE) instead of aborting the
	// account creation with a duplicate key.
	insertMetadata := buildInsertIgnore(metadataTable, []string{"account_id", "entry_key", "entry_value"})
	for _, key := range sortedStringKeys(record.Metadata) {
		if _, err = database.ExecContext(ctx, insertMetadata, id, key, record.Metadata[key]); err != nil {
			_ = tx.Rollback()
			return false, err
		}
	}
	if err = ctx.Err(); err != nil {
		_ = tx.Rollback()
		return false, err
	}
	if err = tx.Commit(); err != nil {
		return false, err
	}
	return true, nil
}
