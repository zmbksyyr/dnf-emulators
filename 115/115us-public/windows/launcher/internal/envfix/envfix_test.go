package envfix

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"dfolauncher/internal/config"
)

// staleDBDir 模拟"打包者开发机"上的旧位置（本机不可能存在）。
const staleDBDir = `F:\__dfo_pathfix_missing__\runtime\storage`

// setup 造一个整合包目录，并把 local.json 的 sqlite_path 写成 legacyPath。
// legacyPath 为空串时写"包内默认位置"（用于"配置本来就正确"的用例）。
//
// 业主 2026-10-05 决策「彻底移除 pgsql 支持」之后，这一包只管 sqlite_path 一项
//（以前还有 postgres_bin / postgres_data 两条 PostgreSQL 路径）。
func setup(t *testing.T, legacyPath string) string {
	t.Helper()
	root := t.TempDir()
	if err := os.MkdirAll(config.StorageDir(root), 0o755); err != nil {
		t.Fatal(err)
	}
	if legacyPath == "" {
		legacyPath = config.DefaultStorageDBPath(root)
	}
	// 用 json.Marshal 构造，避免手工拼接时反斜杠被当成转义序列（\t / \r）导致 JSON 非法。
	raw, err := json.MarshalIndent(map[string]any{
		"driver":      "sqlite",
		"sqlite_path": filepath.ToSlash(legacyPath),
		"keep_me":     "keep-me",
	}, "", "  ")
	if err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(config.LocalJSONPath(root), raw, 0o644); err != nil {
		t.Fatal(err)
	}
	return root
}

// TestDetectAndFixStalePath 覆盖核心场景：整合包搬走后 sqlite_path 指向的目录没了
// → 检测到并能修好（改回包内默认位置）。
func TestDetectAndFixStalePath(t *testing.T) {
	root := setup(t, filepath.Join(staleDBDir, "dfolan.sqlite3"))

	issues := Detect(root)
	if len(issues) != 1 || issues[0].Key != "sqlite_path" {
		t.Fatalf("应检测到 1 处失效（sqlite_path），实际 %+v", issues)
	}

	changed, err := Fix(root)
	if err != nil {
		t.Fatalf("Fix 失败：%v", err)
	}
	if len(changed) != 1 {
		t.Fatalf("应修复 1 处，实际 %v", changed)
	}
	if rest := Detect(root); len(rest) != 0 {
		t.Fatalf("修复后不应再有失效项：%+v", rest)
	}

	d, err := config.Open(config.LocalJSONPath(root))
	if err != nil {
		t.Fatal(err)
	}
	want := filepath.ToSlash(config.DefaultStorageDBPath(root))
	if got := filepath.ToSlash(d.Get("sqlite_path")); got != want {
		t.Errorf("sqlite_path 未指向包内默认位置：%q，want %q", got, want)
	}
	// 关键：其它字段必须原样保留（玩家手写过的东西不碰）。
	if d.Get("keep_me") != "keep-me" {
		t.Errorf("无关字段被改写：%q", d.Get("keep_me"))
	}
}

// TestNoIssuesWhenPathIsValid 配置本来就正确时不报问题、不做改动。
func TestNoIssuesWhenPathIsValid(t *testing.T) {
	root := setup(t, "")
	if issues := Detect(root); len(issues) != 0 {
		t.Fatalf("配置有效时不应报告问题：%+v", issues)
	}
	changed, err := Fix(root)
	if err != nil {
		t.Fatalf("Fix 失败：%v", err)
	}
	if len(changed) != 0 {
		t.Fatalf("不应有改动：%v", changed)
	}
}

// TestExistingDirectoryIsNeverRewritten 是最重要的安全边界：
// sqlite_path 所在目录**存在**（库文件可能就在那儿）时，即便它不在包内标准位置，也绝不改写。
func TestExistingDirectoryIsNeverRewritten(t *testing.T) {
	// 真实存在、但不是包内默认位置的目录（模拟"包搬走了、旧盘还在"）。
	elsewhere := t.TempDir()
	dbPath := filepath.Join(elsewhere, "dfolan.sqlite3")
	root := setup(t, dbPath)

	if issues := Detect(root); len(issues) != 0 {
		t.Fatalf("目录存在时不该判为失效：%+v", issues)
	}
	if _, err := Fix(root); err != nil {
		t.Fatalf("Fix 失败：%v", err)
	}
	d, err := config.Open(config.LocalJSONPath(root))
	if err != nil {
		t.Fatal(err)
	}
	if got := filepath.ToSlash(d.Get("sqlite_path")); got != filepath.ToSlash(dbPath) {
		t.Errorf("存在的存档路径被改写了：%q → %q", filepath.ToSlash(dbPath), got)
	}
}

// TestOutsideMissingFileWithPackSaveIsFixed 覆盖 2026-10-06 补的那条失效形态：
// 配置指向**整合包之外**、那里并没有库文件，而**包内已经有一份存档** ——
// "整合包被复制/解包时把别人机器上的绝对路径一起带过来了"。
//
// 现场症状：GM 打开后"没有任何输出，也没有任何数据"（读的是一份不存在/空的库），
// 点「一键完成主线任务」也什么都做不了；游戏那边会把新存档写进别的树。
func TestOutsideMissingFileWithPackSaveIsFixed(t *testing.T) {
	// 目录存在（老判据不命中），只是库文件不在 —— 正是"绝对路径从别的树带过来"的形态。
	root := setup(t, filepath.Join(t.TempDir(), "dfolan.sqlite3"))
	// 包内已经有一份真存档（默认位置那个文件存在）。
	if err := os.WriteFile(config.DefaultStorageDBPath(root), []byte("SQLITE"), 0o644); err != nil {
		t.Fatal(err)
	}

	issues := Detect(root)
	if len(issues) != 1 || issues[0].Key != "sqlite_path" {
		t.Fatalf("应检测到 1 处失效（sqlite_path），实际 %+v", issues)
	}
	changed, err := Fix(root)
	if err != nil {
		t.Fatalf("Fix 失败：%v", err)
	}
	if len(changed) != 1 {
		t.Fatalf("应修复 1 处，实际 %v", changed)
	}
	d, err := config.Open(config.LocalJSONPath(root))
	if err != nil {
		t.Fatal(err)
	}
	if got, want := filepath.ToSlash(d.Get("sqlite_path")), filepath.ToSlash(config.DefaultStorageDBPath(root)); got != want {
		t.Errorf("sqlite_path 未指回包内存档：%q，want %q", got, want)
	}
	// 包内那份存档必须原样还在（修复只改配置，绝不动库文件）。
	if _, err := os.Stat(config.DefaultStorageDBPath(root)); err != nil {
		t.Errorf("修复把包内存档弄丢了：%v", err)
	}
}

// TestInsideMissingFileIsNeverRewritten 包内位置、库文件还没被服务端创建时不许改：
// 那正是"先启动一次游戏就会建库"的正常状态。
func TestInsideMissingFileIsNeverRewritten(t *testing.T) {
	// legacyPath 传空串 = 写包内默认位置（setup 的既有约定）。
	root := setup(t, "")
	if issues := Detect(root); len(issues) != 0 {
		t.Fatalf("包内默认位置不该判为失效：%+v", issues)
	}
}

// TestOutsideMissingFileWithoutPackSaveIsLeftAlone 包外路径的库文件不在、但包里也没有存档时
// 一个字都不改：没有更好的去处，凭空指到包内等于让服务端另开一份新库。
func TestOutsideMissingFileWithoutPackSaveIsLeftAlone(t *testing.T) {
	// 目录存在（所以不会命中"目录不存在"那条老判据），只是库文件不在。
	dbPath := filepath.Join(t.TempDir(), "dfolan.sqlite3")
	root := setup(t, dbPath)
	if issues := Detect(root); len(issues) != 0 {
		t.Fatalf("包里没有存档时不该改写：%+v", issues)
	}
}

// TestOutsideExistingFileIsLeftAlone 包外的库文件**确实在**时绝不改写（玩家自己的存档，
// 可能在别的盘/U 盘上）—— 这是既有的安全边界，新增判据不许越过去。
func TestOutsideExistingFileIsLeftAlone(t *testing.T) {
	elsewhere := t.TempDir()
	dbPath := filepath.Join(elsewhere, "dfolan.sqlite3")
	if err := os.WriteFile(dbPath, []byte("SQLITE"), 0o644); err != nil {
		t.Fatal(err)
	}
	root := setup(t, dbPath)
	// 即便包里也有一份存档，也必须以配置里那份（存在的）为准。
	if err := os.WriteFile(config.DefaultStorageDBPath(root), []byte("PACK"), 0o644); err != nil {
		t.Fatal(err)
	}
	if issues := Detect(root); len(issues) != 0 {
		t.Fatalf("包外已存在的存档不该被改写：%+v", issues)
	}
}

// TestDetectWithoutLocalJSON 尚未初始化时不报"路径失效"（那不是失效，而是还没配置）。
func TestDetectWithoutLocalJSON(t *testing.T) {
	root := t.TempDir()
	if issues := Detect(root); len(issues) != 0 {
		t.Fatalf("未初始化时不应报告问题：%+v", issues)
	}
	changed, err := Fix(root)
	if err != nil {
		t.Fatalf("Fix 失败：%v", err)
	}
	if len(changed) != 0 {
		t.Fatalf("未初始化时不应有改动：%v", changed)
	}
}

// TestHintMentionsFix 提示文案要能让玩家看懂并知道可以一键修复。
func TestHintMentionsFix(t *testing.T) {
	root := setup(t, filepath.Join(staleDBDir, "dfolan.sqlite3"))
	hint := Hint(Detect(root))
	if !strings.Contains(hint, "sqlite_path") || !strings.Contains(hint, "修复路径") {
		t.Errorf("提示文案不合适：%s", hint)
	}
}
