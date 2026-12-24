package storeboot

import (
	"os"
	"strings"
	"testing"

	"dfolauncher/internal/config"
)

// 状态机只剩两态：活动档写实了 sqlite_path 就是就绪，否则可以落一份。
//
// 历史的 conflict / stale / orphan-db 都是 pgdata 的状态（"有配置没库" / "initdb 没做完" /
// "有库没配置"），随 PostgreSQL 支持一起删除（业主 2026-10-05）。
func TestDetect(t *testing.T) {
	root := t.TempDir()
	if st := Detect(root); st != StateNoInit {
		t.Fatalf("空环境期望 no-init，实际 %s", st)
	}

	if err := os.MkdirAll(config.StorageDir(root), 0o755); err != nil {
		t.Fatal(err)
	}
	// 档存在但没写 sqlite_path：仍然算"没写实"，等 EnsureStorageRoute 补。
	if err := os.WriteFile(config.LocalJSONPath(root), []byte("{}\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if st := Detect(root); st != StateNoInit {
		t.Fatalf("没写 sqlite_path 时期望 no-init，实际 %s", st)
	}

	profile := `{"driver":"sqlite","sqlite_path":"C:/db/dfolan.sqlite3"}`
	if err := os.WriteFile(config.LocalJSONPath(root), []byte(profile), 0o644); err != nil {
		t.Fatal(err)
	}
	if st := Detect(root); st != StateReady {
		t.Fatalf("写实了 sqlite_path 期望 ready，实际 %s", st)
	}
}

// 状态说明必须说清"存档是那个库文件、别删"，并且对两态都给得出话。
func TestExplainState(t *testing.T) {
	root := t.TempDir()
	ready := ExplainState(root, StateReady)
	if !strings.Contains(ready, "就绪") || !strings.Contains(ready, "别") && !strings.Contains(ready, "请勿") {
		t.Errorf("ready 说明 = %q", ready)
	}
	noinit := ExplainState(root, StateNoInit)
	if !strings.Contains(noinit, "尚未初始化") {
		t.Errorf("no-init 说明 = %q", noinit)
	}
}

// "初始化"= 落一份 SQLite 档：不碰 init-storage、不预建空的库文件。
func TestInitialize(t *testing.T) {
	root := t.TempDir()
	res, err := Initialize(Options{Root: root}, nil)
	if err != nil {
		t.Fatalf("初始化失败：%v", err)
	}
	if res.Driver != "sqlite" {
		t.Fatalf("结果里的档位 = %q，want sqlite", res.Driver)
	}
	if res.ConfigPath != config.LocalJSONPath(root) {
		t.Errorf("config_path = %q，want %q", res.ConfigPath, config.LocalJSONPath(root))
	}
	if st := Detect(root); st != StateReady {
		t.Fatalf("初始化后期望 ready，实际 %s", st)
	}
	// 不预建库文件：库与表结构由服务端首次连接时按自己的迁移账本创建。
	if _, err := os.Stat(config.StorageDBPath(root)); !os.IsNotExist(err) {
		t.Errorf("初始化不应创建库文件本身，实际 err=%v", err)
	}
	// 已就绪时拒绝重复初始化（绝不覆盖玩家手上的配置）。
	if _, err := Initialize(Options{Root: root}, nil); err == nil {
		t.Error("已就绪时 Initialize 应被拒绝")
	}
	// 没有包根时明确报错。
	if _, err := Initialize(Options{}, nil); err == nil {
		t.Error("空 root 应报错")
	}
}

// 去 Python 的回归门禁：本包的**运行期源码**里不许再出现拉起 Python 或 Python 脚本的痕迹。
//
// 这是"启动链不再有 Python"这条决策唯一会随时间腐化的地方：注释、路径拼接、错误文案都可能
// 被后来者顺手加回来。测试直接读源码（同 internal/prebuilt 的源码级守门那种做法），
// 命中即失败并指出文件与行号；_test.go 不在扫描范围内（测试里说明历史是允许的）。
func TestStorebootSourcesHaveNoPythonLaunchPath(t *testing.T) {
	needles := []string{"toolpath.Python", `"python"`, "python.exe", "bootstrap_local.py"}
	entries, err := os.ReadDir(".")
	if err != nil {
		t.Fatal(err)
	}
	scanned := 0
	for _, entry := range entries {
		name := entry.Name()
		if entry.IsDir() || !strings.HasSuffix(name, ".go") || strings.HasSuffix(name, "_test.go") {
			continue
		}
		body, err := os.ReadFile(name)
		if err != nil {
			t.Fatal(err)
		}
		scanned++
		for lineNumber, line := range strings.Split(string(body), "\n") {
			for _, needle := range needles {
				if strings.Contains(line, needle) {
					t.Errorf("%s:%d 仍出现 %q：%s", name, lineNumber+1, needle, strings.TrimSpace(line))
				}
			}
		}
	}
	if scanned == 0 {
		t.Fatal("没有扫描到任何运行期源码，测试本身失效了")
	}
}

// 去 PostgreSQL 的回归门禁：本包的运行期源码里不许再出现任何 PG 实现痕迹。
//
// 业主 2026-10-05 决策「彻底移除 pgsql 支持」—— 这一包以前是 PG 初始化（建库 / 起停 /
// 口令修复）的主场，最容易把旧路径顺手带回来。
//
// 只查**代码形状**的记号（数据目录名 / 可执行文件名 / 配置字段名 / 端口号），
// 不查散文中可能出现的品牌名 —— 注释里说明历史是允许的。
func TestStorebootSourcesHaveNoPostgres(t *testing.T) {
	needles := []string{
		"pgdata", "pg_ctl", "PG_VERSION", "initdb", "createdb",
		"postgres_dsn", "postgres_bin", "postgres_data", "25438",
	}
	entries, err := os.ReadDir(".")
	if err != nil {
		t.Fatal(err)
	}
	scanned := 0
	for _, entry := range entries {
		name := entry.Name()
		if entry.IsDir() || !strings.HasSuffix(name, ".go") || strings.HasSuffix(name, "_test.go") {
			continue
		}
		body, err := os.ReadFile(name)
		if err != nil {
			t.Fatal(err)
		}
		scanned++
		for lineNumber, line := range strings.Split(string(body), "\n") {
			for _, needle := range needles {
				if strings.Contains(line, needle) {
					t.Errorf("%s:%d 仍出现 %q：%s", name, lineNumber+1, needle, strings.TrimSpace(line))
				}
			}
		}
	}
	if scanned == 0 {
		t.Fatal("没有扫描到任何运行期源码，测试本身失效了")
	}
}
