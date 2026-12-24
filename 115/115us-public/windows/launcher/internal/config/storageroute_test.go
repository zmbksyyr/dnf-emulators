package config

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// readFileText 读文件并断言"UTF-8 无 BOM + 结尾换行"——这是整合包既有脚本的写文件约定，
// 服务端与启动器都按它读档（带 BOM 的 JSON 会被裸 Unmarshal 整份读空）。
func readFileText(t *testing.T, path string) string {
	t.Helper()
	raw, err := os.ReadFile(path)
	if err != nil {
		t.Fatalf("读取 %s 失败：%v", path, err)
	}
	if len(raw) >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF {
		t.Fatalf("%s 带了 UTF-8 BOM（约定是无 BOM）", path)
	}
	text := string(raw)
	if !strings.HasSuffix(text, "\n") {
		t.Fatalf("%s 结尾没有换行", path)
	}
	return text
}

// decodeInto 把一份档读成 map（顺带证明它确实能被 JSON 解析）。
func decodeInto(t *testing.T, path string) map[string]any {
	t.Helper()
	var profile map[string]any
	if err := json.Unmarshal([]byte(readFileText(t, path)), &profile); err != nil {
		t.Fatalf("%s 不是合法 JSON：%v", path, err)
	}
	return profile
}

// EnsureStorageRoute 的两条主分支与幂等性：
//   - 全新 root（没有 local.json）→ 落一份 SQLite 档，changed=true；
//   - 已经有了 → 一个字节都不动，changed=false（别覆盖玩家手写过的路径）。
func TestEnsureStorageRoute(t *testing.T) {
	root := t.TempDir()
	changed, err := EnsureStorageRoute(root)
	if err != nil {
		t.Fatal(err)
	}
	if !changed {
		t.Fatal("全新 root 应落一份档（changed=true）")
	}

	local := LocalJSONPath(root)
	profile := decodeInto(t, local)
	if profile["driver"] != "sqlite" {
		t.Fatalf("活动档 driver = %v，want sqlite", profile["driver"])
	}
	// 服务端明确拒绝相对路径，所以 sqlite_path 必须是绝对路径。
	sqlitePath, _ := profile["sqlite_path"].(string)
	if sqlitePath == "" || !filepath.IsAbs(sqlitePath) {
		t.Fatalf("sqlite_path 必须是绝对路径，实际 %q", sqlitePath)
	}
	if filepath.Base(sqlitePath) != sqliteDBFileName {
		t.Fatalf("库文件应是 %s，实际 %q", sqliteDBFileName, sqlitePath)
	}
	// 服务端首次连接会自己建库文件：落档不该顺手建一个空文件出来。
	if _, err := os.Stat(sqlitePath); !os.IsNotExist(err) {
		t.Fatalf("落档不应创建库文件本身（服务端首次连接时创建），实际 err=%v", err)
	}

	// 幂等：第二次不改文件。
	before := readFileText(t, local)
	if changed, err = EnsureStorageRoute(root); err != nil || changed {
		t.Fatalf("第二次 Ensure 不应改写文件：changed=%v err=%v", changed, err)
	}
	if readFileText(t, local) != before {
		t.Fatal("第二次 Ensure 改动了活动档")
	}
}

// 活动档"没有任何引擎字段"（手写的 {}）必须被补成 SQLite 档：那种档在服务端眼里是
// "PostgreSQL + 缺 DSN"（它自己的默认档），会以 storage configuration incomplete 失败，
// 失败点离原因很远。
func TestEnsureStorageRouteRepairsEnginelessProfile(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(StorageDir(root), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(LocalJSONPath(root), []byte("{}\n"), 0o644); err != nil {
		t.Fatal(err)
	}

	changed, err := EnsureStorageRoute(root)
	if err != nil || !changed {
		t.Fatalf("空档应被补成 SQLite 档：changed=%v err=%v", changed, err)
	}
	if got := decodeInto(t, LocalJSONPath(root))["driver"]; got != "sqlite" {
		t.Fatalf("补写后 driver = %v，want sqlite", got)
	}
	if !SQLitePathConfigured(root) {
		t.Fatal("补写后应能读出 sqlite_path")
	}
}

// 档里已经写了 sqlite_path（玩家 / 发布方手写过）：一个字节都不动。
func TestEnsureStorageRouteKeepsWrittenPath(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(StorageDir(root), 0o755); err != nil {
		t.Fatal(err)
	}
	body := "{\n    \"driver\": \"sqlite\",\n    \"sqlite_path\": \"D:\\\\saves\\\\mine.sqlite3\"\n}\n"
	if err := os.WriteFile(LocalJSONPath(root), []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	if changed, err := EnsureStorageRoute(root); err != nil || changed {
		t.Fatalf("已有 sqlite_path 时不该改写：changed=%v err=%v", changed, err)
	}
	if got := readFileText(t, LocalJSONPath(root)); got != body {
		t.Fatalf("已有 sqlite_path 的档被改动了：\n got %q\nwant %q", got, body)
	}
	if got, want := StorageDBPath(root), filepath.FromSlash("D:/saves/mine.sqlite3"); got != want {
		t.Fatalf("StorageDBPath = %q，want %q", got, want)
	}
}

// 写坏的（不是合法 JSON）活动档必须明确报错、绝不静默覆盖：那可能是一份手工维护的配置。
func TestEnsureStorageRouteRefusesBrokenProfile(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(StorageDir(root), 0o755); err != nil {
		t.Fatal(err)
	}
	body := "{ \"sqlite_path\": \"C:/db/x.db\", oops\n"
	if err := os.WriteFile(LocalJSONPath(root), []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	if _, err := EnsureStorageRoute(root); err == nil {
		t.Fatal("非法 JSON 应报错而不是被覆盖")
	}
	if readFileText(t, LocalJSONPath(root)) != body {
		t.Fatal("报错路径上不该改动文件")
	}
}

// 档里写着别的引擎（driver 非空且不是 sqlite）：现在只支持内置 SQLite，
// 必须明确报错并指名文件，**绝不**静默改写成 SQLite（那等于替玩家改档）。
func TestEnsureStorageRouteRefusesForeignDriver(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(StorageDir(root), 0o755); err != nil {
		t.Fatal(err)
	}
	body := "{\n    \"driver\": \"postgres\",\n    \"postgres_dsn\": \"postgres://x\"\n}\n"
	if err := os.WriteFile(LocalJSONPath(root), []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	_, err := EnsureStorageRoute(root)
	if err == nil {
		t.Fatal("非 sqlite 的 driver 应报错")
	}
	if !strings.Contains(err.Error(), "driver") || !strings.Contains(err.Error(), "local.json") {
		t.Fatalf("报错应指名 driver 与文件，实际 %v", err)
	}
	if got := readFileText(t, LocalJSONPath(root)); got != body {
		t.Fatalf("报错路径上不该改动文件：\n got %q\nwant %q", got, body)
	}
}

// DescribeStorageRoute：给出包内相对短路径 + 库文件名，不泄露整合包的绝对路径。
func TestDescribeStorageRoute(t *testing.T) {
	root := t.TempDir()
	if _, err := EnsureStorageRoute(root); err != nil {
		t.Fatal(err)
	}
	desc := DescribeStorageRoute(root)
	if !strings.HasPrefix(desc, "SQLite（") || !strings.Contains(desc, sqliteDBFileName) {
		t.Fatalf("描述 = %q", desc)
	}
	if strings.Contains(desc, root) {
		t.Errorf("包内路径应显示成相对路径，实际 %q", desc)
	}
	if !strings.Contains(desc, `runtime\storage`) && !strings.Contains(desc, "runtime/storage") {
		t.Errorf("描述里应能看出存储目录，实际 %q", desc)
	}

	// 缺档时也能描述（回退到默认位置），不 panic、不报错。
	desc = DescribeStorageRoute(t.TempDir())
	if !strings.Contains(desc, sqliteDBFileName) {
		t.Fatalf("缺档时的描述 = %q", desc)
	}
}
