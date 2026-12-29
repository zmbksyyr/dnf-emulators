package characters

import (
	"context"
	"database/sql/driver"
	"testing"

	"modernc.org/sqlite"
)

// Test-binary-only workaround for this Windows host: the pinned modernc
// sqlite build rolls back file-backed statements under the default rollback
// journal (the journal cannot be removed/committed here). The production Open
// path is intentionally untouched; for tests we put each connection into
// MEMORY journal mode. :memory: databases are unaffected and SQL transaction
// semantics (including rollback on error) remain the same.
func init() {
	sqlite.RegisterConnectionHook(func(conn sqlite.ExecQuerierContext, dsn string) error {
		// On this Windows host modernc's default rollback journal rolls back
		// every file-backed statement. Starting a connection in MEMORY mode lets
		// the repository's own Open() pragmas (including WAL) run normally; the
		// production Open path is not modified.
		ctx := context.Background()
		_, err := conn.ExecContext(ctx, "PRAGMA journal_mode=MEMORY", []driver.NamedValue(nil))
		return err
	})
}

var _ = testing.Short
