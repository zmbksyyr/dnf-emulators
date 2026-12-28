//go:build linux

package database

// Settings are applied by the driver on EVERY connection, including replacement
// connections. They do not alter the schema, page size or existing player data.
// journal_size_limit limits retained WAL after checkpoints, not active WAL growth.
func sqlitePlatformParameters() string {
	return "&_pragma=cache_size(-8192)&_pragma=mmap_size(0)&_pragma=wal_autocheckpoint(512)&_pragma=journal_size_limit(67108864)"
}
