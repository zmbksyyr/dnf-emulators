package config

import (
	"os"
	"path/filepath"
	"testing"
)

// 启动器只认内置 SQLite 这一档（业主 2026-10-05「彻底移除 pgsql 支持」），
// 所以这里只钉两件事：库文件路径怎么读出来、以及"档里到底写实了没有"。
func TestStorageDBPath(t *testing.T) {
	// 没有 local.json（全新整合包）：回退到包内默认位置。
	root := t.TempDir()
	want := filepath.Join(StorageDir(root), sqliteDBFileName)
	if got := StorageDBPath(root); got != want {
		t.Errorf("缺档时 StorageDBPath = %q，want %q", got, want)
	}
	if SQLitePathConfigured(root) {
		t.Error("缺档时不算写实了 sqlite_path")
	}

	// 档里写了 sqlite_path：以它为准（服务端要求绝对路径，启动器原样读出）。
	written := t.TempDir()
	if err := os.MkdirAll(StorageDir(written), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(LocalJSONPath(written),
		[]byte(`{"driver":"sqlite","sqlite_path":"C:/db/game.db"}`), 0o644); err != nil {
		t.Fatal(err)
	}
	if got, want := StorageDBPath(written), filepath.FromSlash("C:/db/game.db"); got != want {
		t.Errorf("档里写了路径时 StorageDBPath = %q，want %q", got, want)
	}
	if !SQLitePathConfigured(written) {
		t.Error("档里写了 sqlite_path 就该算写实")
	}

	// 带 BOM 的档也要能读（服务端与启动器都得容忍它）。
	bom := t.TempDir()
	if err := os.MkdirAll(StorageDir(bom), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(LocalJSONPath(bom),
		[]byte("\ufeff"+`{"sqlite_path":"C:/db/bom.db"}`), 0o644); err != nil {
		t.Fatal(err)
	}
	if got, want := StorageDBPath(bom), filepath.FromSlash("C:/db/bom.db"); got != want {
		t.Errorf("带 BOM 的档没读出来：%q，want %q", got, want)
	}

	// 档存在但没写 sqlite_path（例如只写了别的字段）：不算写实，等 EnsureStorageRoute 补。
	partial := t.TempDir()
	if err := os.MkdirAll(StorageDir(partial), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(LocalJSONPath(partial), []byte(`{"max_connections":12}`), 0o644); err != nil {
		t.Fatal(err)
	}
	if SQLitePathConfigured(partial) {
		t.Error("没写 sqlite_path 时不该算写实")
	}
}
