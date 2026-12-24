package cacheclean

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

// 造一个假的整合包目录，只放运行时缓存（不碰真的 storage/源码）。
func newPack(t *testing.T) string {
	t.Helper()
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server", "work", "dfo-lan", "runtime"), 0o755); err != nil {
		t.Fatal(err)
	}
	return root
}

func write(t *testing.T, path, content string, mod time.Time) {
	t.Helper()
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, []byte(content), 0o644); err != nil {
		t.Fatal(err)
	}
	if !mod.IsZero() {
		if err := os.Chtimes(path, mod, mod); err != nil {
			t.Fatal(err)
		}
	}
}

// PVF 归档缓存（每个约 160 MB）只保留最新 1 个，更早的删掉。
func TestPruneKeepsNewestPVFCacheOnly(t *testing.T) {
	root := newPack(t)
	base := filepath.Join(root, "server", "work", "dfo-lan", "runtime", "pvf-cache")
	now := time.Now()
	write(t, filepath.Join(base, "archive-meta-old.pvfc"), strings.Repeat("x", 2048), now.Add(-3*time.Hour))
	write(t, filepath.Join(base, "archive-meta-mid.pvfc"), strings.Repeat("x", 1024), now.Add(-2*time.Hour))
	write(t, filepath.Join(base, "archive-meta-new.pvfc"), strings.Repeat("x", 512), now)

	res := Prune(Options{Root: root})
	if res.Freed < 1024 {
		t.Errorf("应释放旧缓存（≥1024 字节），实际 %d", res.Freed)
	}
	if _, err := os.Stat(filepath.Join(base, "archive-meta-new.pvfc")); err != nil {
		t.Error("最新的 PVF 缓存必须保留")
	}
	for _, gone := range []string{"archive-meta-old.pvfc", "archive-meta-mid.pvfc"} {
		if _, err := os.Stat(filepath.Join(base, gone)); !os.IsNotExist(err) {
			t.Errorf("旧缓存应被删除：%s", gone)
		}
	}
	if len(res.Removed) != 2 {
		t.Errorf("应记录 2 项删除，实际 %v", res.Removed)
	}
}

// 运行日志目录 roles_* 只留最近 N 次；update-cache 一律清掉；update-backup 留最近 N 份。
func TestPruneRunDirsUpdateCacheAndBackups(t *testing.T) {
	root := newPack(t)
	runtimeDir := filepath.Join(root, "server", "work", "dfo-lan", "runtime")
	now := time.Now()
	for i := 0; i < 14; i++ {
		write(t, filepath.Join(runtimeDir, "roles_run_"+string(rune('a'+i)), "client.log"),
			"log", now.Add(-time.Duration(i)*time.Minute))
	}
	write(t, filepath.Join(runtimeDir, "update-cache", "blob.bin"), strings.Repeat("y", 4096), now)
	write(t, filepath.Join(runtimeDir, "update-backup", "20260101-000000", "old.go"), "old", now.Add(-72*time.Hour))
	write(t, filepath.Join(runtimeDir, "update-backup", "20260102-000000", "old.go"), "old", now.Add(-48*time.Hour))
	write(t, filepath.Join(runtimeDir, "update-backup", "20260103-000000", "old.go"), "old", now)

	res := Prune(Options{Root: root, KeepRunDirs: 3, KeepBackups: 1})

	runs, err := os.ReadDir(runtimeDir)
	if err != nil {
		t.Fatal(err)
	}
	var kept []string
	for _, e := range runs {
		if strings.HasPrefix(e.Name(), "roles_") {
			kept = append(kept, e.Name())
		}
	}
	if len(kept) != 3 {
		t.Errorf("运行目录应只留 3 个，实际 %d 个：%v", len(kept), kept)
	}
	if _, err := os.Stat(filepath.Join(runtimeDir, "update-cache")); !os.IsNotExist(err) {
		t.Error("update-cache 应被清掉（正常更新成功后自己也会删）")
	}
	backups, _ := os.ReadDir(filepath.Join(runtimeDir, "update-backup"))
	if len(backups) != 1 {
		t.Errorf("更新备份应只留 1 份，实际 %d 份", len(backups))
	}
	if res.Freed <= 0 {
		t.Error("应报告释放字节数")
	}
}

// 绝不能碰存档与运行时状态文件。
func TestPruneNeverTouchesStorageOrState(t *testing.T) {
	root := newPack(t)
	runtimeDir := filepath.Join(root, "server", "work", "dfo-lan", "runtime")
	// 存档 = runtime\storage 下的 SQLite 库文件与它的配置（业主 2026-10-05「彻底移除
	// pgsql 支持」之后只有这一份；以前这里是 pgdata/PG_VERSION）。
	write(t, filepath.Join(runtimeDir, "storage", "dfolan.sqlite3"), "SQLITE-DB", time.Now())
	write(t, filepath.Join(runtimeDir, "storage", "local.json"), `{"driver":"sqlite"}`, time.Now())
	write(t, filepath.Join(runtimeDir, "update-state.json"), "{}", time.Now())
	write(t, filepath.Join(runtimeDir, "pvf-cache", "a.pvfc"), "a", time.Now().Add(-time.Hour))
	write(t, filepath.Join(runtimeDir, "pvf-cache", "b.pvfc"), "b", time.Now())

	Prune(Options{Root: root})

	for _, must := range []string{
		filepath.Join(runtimeDir, "storage", "dfolan.sqlite3"),
		filepath.Join(runtimeDir, "storage", "local.json"),
		filepath.Join(runtimeDir, "update-state.json"),
	} {
		if _, err := os.Stat(must); err != nil {
			t.Errorf("不该被清理：%s（%v）", must, err)
		}
	}
}

// pvfinspect-primer 只在明显过期时才删。
func TestPrunePrimerOnlyWhenStale(t *testing.T) {
	root := newPack(t)
	runtimeDir := filepath.Join(root, "server", "work", "dfo-lan", "runtime")
	primer := filepath.Join(runtimeDir, "pvfinspect-primer", "equ", "x.bin")
	write(t, primer, strings.Repeat("z", 1024), time.Now())

	Prune(Options{Root: root, PrimerMaxAge: 14 * 24 * time.Hour})
	if _, err := os.Stat(primer); err != nil {
		t.Error("新鲜的 primer 不该被删（服务端可能要复用）")
	}

	old := time.Now().Add(-30 * 24 * time.Hour)
	if err := os.Chtimes(filepath.Join(runtimeDir, "pvfinspect-primer"), old, old); err != nil {
		t.Fatal(err)
	}
	Prune(Options{Root: root, PrimerMaxAge: 14 * 24 * time.Hour})
	if _, err := os.Stat(filepath.Join(runtimeDir, "pvfinspect-primer")); !os.IsNotExist(err) {
		t.Error("过期 primer 应被删掉")
	}
}

// Go 构建缓存：默认不在 Prune 里清（构建路径会单独清），IncludeBuildCache 时才清，
// 且只清 gocache、保留 pkg/mod 依赖缓存。
func TestBuildCacheCleaningKeepsModuleCache(t *testing.T) {
	root := newPack(t)
	gopath := filepath.Join(root, "tools", "gopath")
	write(t, filepath.Join(gopath, "gocache", "00", "blob"), strings.Repeat("c", 2048), time.Now())
	write(t, filepath.Join(gopath, "pkg", "mod", "example.com", "dep@v1", "go.mod"), "module dep\n", time.Now())

	Prune(Options{Root: root}) // 默认不清构建缓存
	if _, err := os.Stat(filepath.Join(gopath, "gocache")); err != nil {
		t.Error("默认 Prune 不该清构建缓存")
	}

	freed := CleanBuildCache(root)
	if freed < 2048 {
		t.Errorf("应报告构建缓存大小（≥2048），实际 %d", freed)
	}
	if _, err := os.Stat(filepath.Join(gopath, "gocache")); !os.IsNotExist(err) {
		t.Error("CleanBuildCache 应删掉 gocache")
	}
	if _, err := os.Stat(filepath.Join(gopath, "pkg", "mod", "example.com", "dep@v1", "go.mod")); err != nil {
		t.Error("依赖缓存（pkg/mod）必须保留：删了下次编译要重新联网下载")
	}
}

// 空 root 与不存在的目录都要安全返回。
func TestPruneEmptyRootIsSafe(t *testing.T) {
	if res := Prune(Options{}); res.Freed != 0 || len(res.Removed) != 0 {
		t.Errorf("空 root 不该做任何事：%+v", res)
	}
	if freed := CleanBuildCache(""); freed != 0 {
		t.Errorf("空 root 不该清任何东西：%d", freed)
	}
}

// server/runtime/pvf-cache 是服务端自己写的磁盘派生缓存（每个约 160 MB，实测攒到 3.4 GB），
// 以前完全不在清理范围内。用户决策（2026-10-05）：只留最新一份。
func TestPruneKeepsNewestPVFDiskCache(t *testing.T) {
	root := t.TempDir()
	disk := filepath.Join(root, "server", "runtime", "pvf-cache")
	if err := os.MkdirAll(disk, 0o755); err != nil {
		t.Fatal(err)
	}
	for i, name := range []string{"archive-meta-old.pvfc", "archive-meta-mid.pvfc", "archive-meta-new.pvfc"} {
		p := filepath.Join(disk, name)
		if err := os.WriteFile(p, []byte("cache"), 0o644); err != nil {
			t.Fatal(err)
		}
		when := time.Now().Add(time.Duration(i-3) * time.Hour) // old < mid < new
		if err := os.Chtimes(p, when, when); err != nil {
			t.Fatal(err)
		}
	}

	res := Prune(Options{Root: root})

	if _, err := os.Stat(filepath.Join(disk, "archive-meta-new.pvfc")); err != nil {
		t.Errorf("最新一份必须保留：%v", err)
	}
	for _, gone := range []string{"archive-meta-old.pvfc", "archive-meta-mid.pvfc"} {
		if _, err := os.Stat(filepath.Join(disk, gone)); err == nil {
			t.Errorf("%s 应被删除（只留最新一份）", gone)
		}
	}
	if len(res.Removed) == 0 {
		t.Error("应记录清理项，便于界面告知释放了多少")
	}
}