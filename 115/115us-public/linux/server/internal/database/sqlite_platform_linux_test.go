//go:build linux

package database

import (
	"context"
	"database/sql"
	"path/filepath"
	"testing"
)

func TestLinuxSQLiteSettingsOnEveryConnection(t *testing.T) {
	ctx := context.Background()
	db, err := openSQLite(ctx, filepath.Join(t.TempDir(), "save.sqlite3"), 3, 5000, true)
	if err != nil {
		t.Fatal(err)
	}
	defer db.Close()
	var held []*sql.Conn
	defer func() {
		for _, c := range held {
			c.Close()
		}
	}()
	for i := 0; i < 3; i++ {
		c, err := db.Conn(ctx)
		if err != nil {
			t.Fatal(err)
		}
		held = append(held, c)
		for key, want := range map[string]int64{"cache_size": -8192, "mmap_size": 0, "wal_autocheckpoint": 512, "journal_size_limit": 67108864, "foreign_keys": 1, "synchronous": 2} {
			var got int64
			if err := c.QueryRowContext(ctx, "PRAGMA "+key).Scan(&got); err != nil {
				t.Fatal(err)
			}
			if got != want {
				t.Errorf("connection=%d %s=%d want %d", i, key, got, want)
			}
		}
	}
}
