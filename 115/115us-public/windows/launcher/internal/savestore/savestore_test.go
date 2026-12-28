package savestore

// savestore_test.go 放"夹具与工具函数"，以及不依赖真实数据库文件的那几条：
// 状态文案与判据（Describe / HumanSize）、候选文件的三道关（CheckCandidate）、
// 会话守卫（CheckIdle）、备份命名（BackupPath）。

import (
	"crypto/sha256"
	"database/sql"
	"encoding/hex"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

// ---------- 夹具 ----------

// openWriter 以"服务端同一套参数"打开一份库（WAL + BEGIN IMMEDIATE 那份 DSN 的最小版）。
//
// 用具夹具的写入一律走它：只有 WAL 模式的库才谈得上"主文件 + 未 checkpoint 的 -wal"，
// 而那正是本包所有安全规矩的由来。
func openWriter(t *testing.T, path string) *sql.DB {
	t.Helper()
	dsn := "file://" + sqliteURIPath(path) + "?_txlock=immediate&_busy_timeout=5000&_journal_mode=WAL&_synchronous=NORMAL"
	db, err := sql.Open(sqliteDriverName, dsn)
	if err != nil {
		t.Fatalf("建库失败（%s）：%v", path, err)
	}
	db.SetMaxOpenConns(1)
	return db
}

// saveFixture 是写进夹具库里的内容。
type saveFixture struct {
	Characters int
	Accounts   int
	Version    int
}

// seedSave 建一份**合法**的本项目存档：必需的三张表 + 指定行数与 user_version。
func seedSave(t *testing.T, path string, fx saveFixture) {
	t.Helper()
	db := openWriter(t, path)
	defer db.Close()
	stmts := []string{
		`CREATE TABLE storage_migrations(id INTEGER PRIMARY KEY, name TEXT NOT NULL)`,
		`CREATE TABLE accounts(id INTEGER PRIMARY KEY, name TEXT NOT NULL)`,
		`CREATE TABLE characters(id INTEGER PRIMARY KEY, account_id INTEGER NOT NULL, name TEXT NOT NULL)`,
	}
	for _, stmt := range stmts {
		if _, err := db.Exec(stmt); err != nil {
			t.Fatalf("建表失败（%s）：%v", stmt, err)
		}
	}
	for i := 1; i <= fx.Accounts; i++ {
		if _, err := db.Exec(`INSERT INTO accounts(id,name) VALUES(?,'acct-'+?)`, i, i); err != nil {
			t.Fatalf("写账号失败：%v", err)
		}
	}
	for i := 1; i <= fx.Characters; i++ {
		if _, err := db.Exec(`INSERT INTO characters(id,account_id,name) VALUES(?,?,'角色'+?)`, i, 1, i); err != nil {
			t.Fatalf("写角色失败：%v", err)
		}
	}
	if _, err := db.Exec(fmt.Sprintf(`PRAGMA user_version = %d`, fx.Version)); err != nil {
		t.Fatalf("写 user_version 失败：%v", err)
	}
}

// foreignSQLite 写一份"是 SQLite、但不是本项目存档"的库（缺必需表）。
func foreignSQLite(t *testing.T, path string) {
	t.Helper()
	db := openWriter(t, path)
	defer db.Close()
	if _, err := db.Exec(`CREATE TABLE something_else(id INTEGER PRIMARY KEY)`); err != nil {
		t.Fatalf("建外部库失败：%v", err)
	}
}

// writeBytes 落一个普通文件（用来造非数据库文件 / 截断文件）。
func writeBytes(t *testing.T, path string, data []byte) {
	t.Helper()
	if err := os.WriteFile(path, data, 0o600); err != nil {
		t.Fatalf("写文件失败（%s）：%v", path, err)
	}
}

// writeAndCheckpoint 建一份合法存档，并把它彻底 checkpoint 干净（-wal 截成 0）。
//
// 用途：用例里凡是拿**主文件字节**当"逐字节没动"判据的，都必须先把夹具置成稳定形态 ——
// 否则任何一次只读探查都可能顺带把 WAL 里的提交写回主文件，用例测的就成了 checkpoint 的
// 时序，而不是被测代码。（只对测试夹具用；服务端正在写的库我们一个字节都不碰。）
func writeAndCheckpoint(t *testing.T, path string, fx saveFixture) {
	t.Helper()
	seedSave(t, path, fx)
	db := openWriter(t, path)
	defer db.Close()
	if _, err := db.Exec(`PRAGMA wal_checkpoint(TRUNCATE)`); err != nil {
		t.Fatalf("checkpoint 夹具失败（%s）：%v", path, err)
	}
}

// ---------- 工具 ----------

// sha256Of 算文件的十六进制 sha256（"一个字节都没动"的判据之一）。
func sha256Of(t *testing.T, path string) string {
	t.Helper()
	data, err := os.ReadFile(path)
	if err != nil {
		t.Fatalf("读文件失败（%s）：%v", path, err)
	}
	sum := sha256.Sum256(data)
	return hex.EncodeToString(sum[:])
}

// sidecarSizes 记录库文件与两个 sidecar 的大小/存在性。
//
// 为什么不比 mtime：服务端每写一笔都会更新 -wal/-shm 的 mtime，那和"我们动了存档"是两回事，
// 只会让用例随机红。checkpoint 的指纹在这三项上：主文件大小（会被写回）、
// -wal 大小（会被截成 0 或删掉）、-wal 是否还在。
func sidecarSizes(t *testing.T, path string) []fileState {
	t.Helper()
	out := make([]fileState, 0, 3)
	for _, p := range []string{path, path + "-wal", path + "-shm"} {
		state := fileState{name: filepath.Base(p)}
		if info, err := os.Stat(p); err == nil {
			state.exists, state.size = true, info.Size()
		}
		out = append(out, state)
	}
	return out
}

// fileState 是一个文件的可观测状态。
type fileState struct {
	name   string
	size   int64
	exists bool
}

// assertSameSidecars 断言原档的 checkpoint 指纹没变。
func assertSameSidecars(t *testing.T, path string, before []fileState) {
	t.Helper()
	after := sidecarSizes(t, path)
	for i := range before {
		if before[i] != after[i] {
			t.Fatalf("原档被动过（checkpoint 的痕迹）：%s\n before %+v\n after  %+v", before[i].name, before[i], after[i])
		}
	}
}

// entriesIn 列出目录下的文件名（目录不存在时返回空列表）。
func entriesIn(t *testing.T, dir string) []string {
	t.Helper()
	items, err := os.ReadDir(dir)
	if err != nil {
		if os.IsNotExist(err) {
			return nil
		}
		t.Fatalf("列目录失败（%s）：%v", dir, err)
	}
	var out []string
	for _, item := range items {
		out = append(out, item.Name())
	}
	return out
}

// stateOfForTest 只读读出 user_version 与某张表的行数（真实 SQL，不靠文件大小猜）。
func stateOfForTest(t *testing.T, path, table string) (int, int64) {
	t.Helper()
	version, rows, err := stateOf(path, table)
	if err != nil {
		t.Fatalf("读 %s 的状态失败：%v", path, err)
	}
	return version, rows
}

// semanticSaveState 把一个存档的"玩家数据"折成一段可比较的文本：表清单 + user_version +
// 每张表逐行内容。用来断言"还原回来的就是原来那一份"。
//
// 为什么不用 sha256：备份是 VACUUM INTO 写出来的**重排副本**（文件头里的写入计数、页布局
// 都与原文件不同），字节比对必然不等 —— 那证明不了数据是否回来了，只会得到一个永远红的用例。
func semanticSaveState(t *testing.T, path string) string {
	t.Helper()
	db, err := openReadonly(path)
	if err != nil {
		t.Fatalf("只读打开 %s 失败：%v", path, err)
	}
	defer db.Close()

	var version int
	if err := db.QueryRow("PRAGMA user_version").Scan(&version); err != nil {
		t.Fatalf("读 %s 的 user_version 失败：%v", path, err)
	}

	tables := []string{"storage_migrations", "accounts", "characters"}
	var b strings.Builder
	fmt.Fprintf(&b, "uv=%d", version)
	for _, table := range tables {
		rows, err := db.Query("SELECT * FROM " + quoteIdent(table))
		if err != nil {
			t.Fatalf("读 %s 的 %s 失败：%v", path, table, err)
		}
		cols, err := rows.Columns()
		if err != nil {
			rows.Close()
			t.Fatalf("读 %s 的列名失败：%v", path, err)
		}
		fmt.Fprintf(&b, "|%s(%s)", table, strings.Join(cols, ","))
		for rows.Next() {
			values := make([]any, len(cols))
			ptrs := make([]any, len(cols))
			for i := range values {
				ptrs[i] = &values[i]
			}
			if err := rows.Scan(ptrs...); err != nil {
				rows.Close()
				t.Fatalf("扫描 %s.%s 失败：%v", path, table, err)
			}
			fmt.Fprintf(&b, "|%v", values)
		}
		if err := rows.Err(); err != nil {
			rows.Close()
			t.Fatalf("遍历 %s.%s 失败：%v", path, table, err)
		}
		rows.Close()
	}
	return b.String()
}

// ---------- 候选文件的三道关 ----------

// TestCheckCandidateRejects 钉住"选错文件绝不能被放行"：非数据库、空文件、
// 别的程序的 SQLite 库、本项目的空库、被截断的库，五种都必须被明确拒绝。
func TestCheckCandidateRejects(t *testing.T) {
	dir := t.TempDir()

	good := filepath.Join(dir, "good.sqlite3")
	seedSave(t, good, saveFixture{Characters: 2, Accounts: 1, Version: 3})
	if err := CheckCandidate(good, nil); err != nil {
		t.Fatalf("合法存档不该被拒绝：%v", err)
	}

	cases := []struct {
		name  string
		build func(path string)
		want  string
	}{
		{"非数据库文件", func(path string) { writeBytes(t, path, []byte(strings.Repeat("not a database at all", 64))) }, "文件头不符"},
		{"空文件", func(path string) { writeBytes(t, path, nil) }, "0 字节"},
		{"别的程序的库", func(path string) { foreignSQLite(t, path) }, "不是本项目的 DFO 存档"},
		{"被截断的库", func(path string) { writeBytes(t, path, truncatedSave(t, good)) }, ""},
		{"指定的是目录", func(path string) { os.MkdirAll(path, 0o755) }, "所选的是一个目录"},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			target := filepath.Join(dir, strings.ReplaceAll(tc.name, " ", "_"))
			tc.build(target)
			err := CheckCandidate(target, nil)
			if err == nil {
				t.Fatalf("%s 竟然被放行了：导入这类文件会把玩家存档覆盖掉", tc.name)
			}
			if tc.want != "" && !strings.Contains(err.Error(), tc.want) {
				t.Errorf("拒绝理由应包含 %q，实际：%v", tc.want, err)
			}
		})
	}
}

// truncatedSave 把一份合法存档截成一半（模拟"拷到一半断电"的残档）。
func truncatedSave(t *testing.T, path string) []byte {
	t.Helper()
	data, err := os.ReadFile(path)
	if err != nil {
		t.Fatalf("读存档失败：%v", err)
	}
	if len(data) < 64 {
		t.Fatalf("夹具太小（%d 字节），截断后测不出东西", len(data))
	}
	return data[:len(data)/2]
}

// TestCheckCandidateRejectsMissingTable 专测"表不缺但缺的是必需表"这一档：
// 库能打开、完整性也过，只是不是本项目的存档。
func TestCheckCandidateRejectsMissingTable(t *testing.T) {
	dir := t.TempDir()
	path := filepath.Join(dir, "partial.sqlite3")
	db := openWriter(t, path)
	defer db.Close()
	for _, stmt := range []string{
		`CREATE TABLE accounts(id INTEGER PRIMARY KEY)`,
		`CREATE TABLE characters(id INTEGER PRIMARY KEY)`,
		// storage_migrations 故意不建。
	} {
		if _, err := db.Exec(stmt); err != nil {
			t.Fatalf("建表失败：%v", err)
		}
	}
	err := CheckCandidate(path, nil)
	if err == nil {
		t.Fatal("缺 storage_migrations 的库必须被拒绝")
	}
	if !strings.Contains(err.Error(), "storage_migrations") {
		t.Errorf("拒绝理由要点名缺哪张表，实际：%v", err)
	}
}

// ---------- 状态判据 ----------

// TestDescribeStates 钉住"页面上的状态必须照实"：文件不存在 / 是目录 / 空文件 /
// 非数据库 / 外部库 / 合法存档，六种状态各自给出可读的一句话与正确的 Exportable/Importable。
func TestDescribeStates(t *testing.T) {
	dir := t.TempDir()

	missing := filepath.Join(dir, "missing.sqlite3")
	st, err := Describe(missing, false, nil)
	if err != nil {
		t.Fatalf("文件不存在不该报错（那是一种正常状态）：%v", err)
	}
	if st.Exists || st.Exportable() || !st.Importable() {
		t.Errorf("不存在的存档：Exportable=false、Importable=true（正是「先放一份存档进去」的场景），实际 %+v", st)
	}
	if !strings.Contains(st.Message, "尚未生成") {
		t.Errorf("状态文案要说清「还没建库」，实际：%s", st.Message)
	}

	asDir := filepath.Join(dir, "adir")
	os.MkdirAll(asDir, 0o755)
	st, _ = Describe(asDir, false, nil)
	if st.Exportable() || st.Importable() || !strings.Contains(st.Reason, "目录") {
		t.Errorf("路径是目录时必须明确拒绝，实际 %+v", st)
	}

	empty := filepath.Join(dir, "empty.sqlite3")
	writeBytes(t, empty, nil)
	st, _ = Describe(empty, false, nil)
	if st.Exportable() || st.Importable() {
		t.Errorf("0 字节存档不可导出也不可被覆盖，实际 %+v", st)
	}

	junk := filepath.Join(dir, "junk.sqlite3")
	writeBytes(t, junk, []byte("this is not a sqlite database"))
	st, _ = Describe(junk, false, nil)
	if st.Exportable() || !strings.Contains(st.Message, "不可读") {
		t.Errorf("非数据库文件必须报「不可读」，实际 %+v", st)
	}

	foreign := filepath.Join(dir, "foreign.sqlite3")
	foreignSQLite(t, foreign)
	st, _ = Describe(foreign, false, nil)
	if st.Exportable() || st.Importable() || !strings.Contains(st.Reason, "不是本项目的 DFO 存档") {
		t.Errorf("外部库必须被认出来，既不导出也不允许被覆盖（Reason 就是界面要显示的拒绝理由），实际 %+v", st)
	}

	good := filepath.Join(dir, "good.sqlite3")
	seedSave(t, good, saveFixture{Characters: 2, Accounts: 1, Version: 3})
	st, err = Describe(good, false, nil)
	if err != nil {
		t.Fatalf("合法存档不该报错：%v", err)
	}
	if !st.Exportable() || !st.Importable() || st.Reason != "" {
		t.Errorf("合法存档应当能导出也能导入，实际 %+v", st)
	}
	if !strings.Contains(st.Message, "存在 · 可读") || !strings.Contains(st.Message, "B") {
		t.Errorf("状态文案要给「存在/可读/大小/时间」，实际：%s", st.Message)
	}
	if st.Tables != len(RequiredTables) || !st.LooksLikeDFO {
		t.Errorf("三张必需表都应认出来：Tables=%d LooksLikeDFO=%v", st.Tables, st.LooksLikeDFO)
	}
	if st.BackupDir != filepath.Join(dir, BackupDirName) {
		t.Errorf("备份目录应是 %s，实际 %s", filepath.Join(dir, BackupDirName), st.BackupDir)
	}

	// 会话在跑：状态照常可读，但 Reason 必须说清"为什么现在不能导入"。
	st, _ = Describe(good, true, nil)
	if st.Reason != sessionRunningReason {
		t.Errorf("游戏在跑时 Reason 必须是那句「先停止游戏」，实际：%s", st.Reason)
	}
	if st.Importable() {
		t.Error("游戏在跑时 Importable 必须为 false")
	}
	if !st.Exportable() {
		t.Error("导出走只读快照，游戏在跑也能导（服务端在写时取的是某一刻的一致状态）")
	}
}

// TestCheckIdle 钉住"游戏在跑就不许替换存档"这条规矩本身（不依赖界面把按钮置灰）。
func TestCheckIdle(t *testing.T) {
	if err := CheckIdle(false); err != nil {
		t.Fatalf("空闲时不该拒绝：%v", err)
	}
	err := CheckIdle(true)
	if err == nil {
		t.Fatal("游戏在跑时必须拒绝")
	}
	if err.Error() != sessionRunningReason {
		t.Errorf("拒绝文案要与界面一致，实际：%s", err.Error())
	}
}

// TestHumanSizeAndBackupPath 钉住两个纯函数的形状：大小文案、备份文件名。
func TestHumanSizeAndBackupPath(t *testing.T) {
	cases := map[int64]string{
		0:           "0 B",
		737280:      "720.0 KB",
		3044712:     "2.9 MB",
		3 * 1 << 30: "3.0 GB",
	}
	for in, want := range cases {
		if got := HumanSize(in); got != want {
			t.Errorf("HumanSize(%d) = %q，want %q", in, got, want)
		}
	}

	stamp := time.Date(2026, 10, 6, 14, 3, 12, 0, time.Local)
	got := BackupPath(filepath.Join("C:", "pack", "runtime", "storage", "dfolan.sqlite3"), stamp)
	want := filepath.Join("C:", "pack", "runtime", "storage", BackupDirName, "dfolan-20261006-140312.sqlite3")
	if got != want {
		t.Errorf("备份路径 = %q，want %q", got, want)
	}
}

// TestDescribeRelativePath 钉住"相对路径一律拒绝"：服务端对相对 sqlite_path 会按它自己的
// 当前目录解析，启动器再按自己的目录解析 —— 两边会落到两个地方。
func TestDescribeRelativePath(t *testing.T) {
	_, err := Describe(filepath.Join("runtime", "storage", "dfolan.sqlite3"), false, nil)
	if err == nil || !strings.Contains(err.Error(), "绝对路径") {
		t.Errorf("相对路径必须被拒绝并说清原因，实际：%v", err)
	}
	_, err = Describe("   ", false, nil)
	if err == nil {
		t.Error("空路径必须被拒绝")
	}
}
