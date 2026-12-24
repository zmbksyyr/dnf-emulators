package dbx

import (
	"context"
	"database/sql"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

// TestEngineForConfig 钉住「只剩一个引擎」这条规则：本版本的 GM 只有 SQLite 一个档位，
// 所以 EngineForConfig 永远回答 sqlite，但仍要校验 driver 字段 —— 引擎名写错必须响亮地报错，
// 而不是悄悄退回 SQLite。
func TestEngineForConfig(t *testing.T) {
	cases := []struct {
		name string
		cfg  Config
		want string
	}{
		{"显式 driver=sqlite", Config{Driver: "sqlite", SQLitePath: "C:/x.db"}, DriverSQLite},
		{"显式 driver 大小写与空白都容忍", Config{Driver: " SQLite "}, DriverSQLite},
		{"只写 sqlite_path ⇒ SQLite", Config{SQLitePath: "C:/x.db"}, DriverSQLite},
		{"什么都没写 ⇒ SQLite（缺 sqlite_path 的报错交给 openSQLite）", Config{}, DriverSQLite},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			got, err := EngineForConfig(tc.cfg)
			if err != nil {
				t.Fatalf("EngineForConfig(%+v) 报错：%v", tc.cfg, err)
			}
			if got != tc.want {
				t.Fatalf("EngineForConfig(%+v) = %q，want %q", tc.cfg, got, tc.want)
			}
		})
	}
	// 品牌写法不是引擎名，只认 sqlite 一个；被移除的 postgres 也必须报错，
	// 而不是「按 SQLite 打开一份没有 sqlite_path 的旧配置」。
	for _, bad := range []string{"mysql", "PostgreSQL", "sqlite3", "postgresql", "postgres"} {
		if _, err := EngineForConfig(Config{Driver: bad}); err == nil {
			t.Fatalf("%q 不是合法引擎名，必须报错而不是悄悄退回某一档", bad)
		}
	}
}

// TestUnportedStatementRefusesSQLite 是移植期的安全底线留下的那一条：
// 只有 PostgreSQL 分支、SQLite 侧没做的语句必须**明确报错**，
// 绝不允许退回去跑一段方言不对的 SQL。
func TestUnportedStatementRefusesSQLite(t *testing.T) {
	q := PGOnly("测试能力")
	if _, err := q.text(); err == nil {
		t.Fatal("未实现的语句必须报错")
	} else if want := "测试能力 在 SQLite 档下尚未实现"; err.Error() != want {
		t.Fatalf("报错应点名功能，实际：%v", err)
	}
	if text, err := PGOnly("占位能力").Lite("l").text(); err != nil || text != "l" {
		t.Fatalf("给了 Lite 就该用 Lite：text=%q err=%v", text, err)
	}
	if text, err := Same("s").text(); err != nil || text != "s" {
		t.Fatalf("Same 应原样返回：text=%q err=%v", text, err)
	}
	if text, err := Portable(`SELECT a WHERE b=$1 AND c=$2`).text(); err != nil ||
		text != `SELECT a WHERE b=?1 AND c=?2` {
		t.Fatalf("Portable 应把 $N 换成 ?N：text=%q err=%v", text, err)
	}
	if text, err := SQLiteOnly("取号", `UPDATE sqlite_sequence SET seq = seq + 1`).text(); err != nil ||
		text != `UPDATE sqlite_sequence SET seq = seq + 1` {
		t.Fatalf("SQLiteOnly 应直接用它的文本：text=%q err=%v", text, err)
	}
	// 没起名字的未实现语句也必须报得出来，而不是返回一条空语句去执行。
	_, err := PGOnly("").text()
	if err == nil || !strings.Contains(err.Error(), "在 SQLite 档下尚未实现") {
		t.Fatalf("未命名语句的报错也要说明「尚未实现」，实际：%v", err)
	}
}

// TestSQLiteDSNCarriesTheDriverContract 钉住连接串里的那几个参数。
//
// 它们不是「随便挑的选项」，而是与存档兼容性绑定的口径（服务端 sqliteDSN 同一套）：
// 少了 _inttotime/_time_integer_format，时间列（整数微秒）会以 int64 回来并扫描失败；
// 少了 _dqs=0，双引号字符串字面量不会被当成错误；少了 _txlock=immediate，写事务就不再
// 串行化，取代 FOR UPDATE 的前提也没了。夹具与诊断工具都用 SQLiteDSN，正是为了不各写一套。
func TestSQLiteDSNCarriesTheDriverContract(t *testing.T) {
	dsn := SQLiteDSN(`C:\Game\dof\115us\x\dfolan.sqlite3`, 5000)
	for _, want := range []string{
		"file:///C:/Game/dof/115us/x/dfolan.sqlite3?",
		"_txlock=immediate", "_busy_timeout=5000", "_foreign_keys=1",
		"_journal_mode=WAL", "_synchronous=NORMAL", "_timezone=UTC",
		"_inttotime=1", "_time_integer_format=unix_micro", "_dqs=0",
	} {
		if !strings.Contains(dsn, want) {
			t.Errorf("连接串缺少 %q：%s", want, dsn)
		}
	}
}

// TestSQLitePlaceholders 钉住占位符改写器的边界：字符串字面量里的 $ 不能被动，
// 单引号内连续两个单引号是转义而不是字符串结束，$1..$12 这类多位编号要完整搬过去。
func TestSQLitePlaceholders(t *testing.T) {
	cases := []struct{ in, want string }{
		{`SELECT a FROM t WHERE b=$1`, `SELECT a FROM t WHERE b=?1`},
		{`SELECT a FROM t WHERE b=$1 AND c=$12`, `SELECT a FROM t WHERE b=?1 AND c=?12`},
		{`SELECT a FROM t WHERE name LIKE '$%' AND b=$1`, `SELECT a FROM t WHERE name LIKE '$%' AND b=?1`},
		{`SELECT '$1' AS lit, b=$1 FROM t`, `SELECT '$1' AS lit, b=?1 FROM t`},
		{`SELECT 'it''s $2' AS lit, b=$2 FROM t`, `SELECT 'it''s $2' AS lit, b=?2 FROM t`},
		{`SELECT a FROM t WHERE b=$1 -- $2 注释里的不算`, `SELECT a FROM t WHERE b=?1 -- $2 注释里的不算`},
		{`SELECT price$ FROM t`, `SELECT price$ FROM t`},
		{`SELECT a FROM t WHERE b=$x`, `SELECT a FROM t WHERE b=$x`},
	}
	for _, tc := range cases {
		if got := sqlitePlaceholders(tc.in); got != tc.want {
			t.Errorf("sqlitePlaceholders(%q)\n got %q\nwant %q", tc.in, got, tc.want)
		}
	}
}

// TestSQLiteNumberedPlaceholders 验证 SQLite 分支用 ?1..?N 显式编号时，参数仍然按
// $1..$N 的顺序绑定 —— 这是「SQLite 分支可以逐字照抄 PG 分支、不必重排参数」的前提，
// 也是本包不把语句写成裸字符串的收益之一。
func TestSQLiteNumberedPlaceholders(t *testing.T) {
	db := openFixture(t, `CREATE TABLE t(a TEXT, b TEXT)`)
	defer db.Close()
	ctx := context.Background()
	// 故意让 $2 先出现：若驱动按「出现顺序」绑定，这里就会写反。
	q := PGOnly("编号占位符").Lite(`INSERT INTO t(a,b) VALUES(?2,?1)`)
	if _, err := db.Exec(ctx, q, "first", "second"); err != nil {
		t.Fatalf("写入失败：%v", err)
	}
	var a, b string
	if err := db.QueryRow(ctx, Same(`SELECT a,b FROM t`).Op("读回")).Scan(&a, &b); err != nil {
		t.Fatalf("读回失败：%v", err)
	}
	if a != "second" || b != "first" {
		t.Fatalf("?1/?2 的绑定顺序不对：a=%q b=%q（want a=second b=first）", a, b)
	}
}

// TestSQLiteSaveShape 验证 GM 真要用到的三类绑定/解码在 SQLite 档下成立：
// JSON 列走 BLOB、created_at 走整数微秒并解成 time.Time、json.RawMessage 两个方向都在。
// 用的是一份真存档（如果本机有），否则跳过。
//
// 真存档要在 temp 里打开，所以先做一份**快照**（snapshotSave）。这里刻意不是"按字节复制"：
// 真存档是 WAL 模式的活库，只抄主文件会得到一份"database disk image is malformed"的残档
//（本机实测：主文件 737,280 B，挂着一份 3 MB 未 checkpoint 的 -wal）。
func TestSQLiteSaveShape(t *testing.T) {
	save := realSavePath(t)
	if save == "" {
		t.Skip("本机没有可用的 SQLite 存档，跳过（设 GM_SQLITE_SAVE 指向一份存档即可运行）")
	}
	copied := filepath.Join(t.TempDir(), "dfolan.sqlite3")
	snapshotSave(t, save, copied)
	db, err := Open(context.Background(), Config{Driver: DriverSQLite, SQLitePath: copied})
	if err != nil {
		t.Fatalf("打开 SQLite 存档失败：%v", err)
	}
	defer db.Close()
	ctx := context.Background()

	// 1) 账号列表（GM 打开时的第一件事）。
	rows, err := db.Query(ctx, Same(`SELECT id, username FROM accounts ORDER BY id`).Op("读取账号列表"))
	if err != nil {
		t.Fatalf("读取账号列表失败：%v", err)
	}
	accounts := 0
	for rows.Next() {
		var id int64
		var name string
		if err := rows.Scan(&id, &name); err != nil {
			t.Fatalf("账号行解码失败：%v", err)
		}
		accounts++
	}
	rows.Close()
	if err := rows.Err(); err != nil {
		t.Fatalf("账号列表迭代失败：%v", err)
	}
	if accounts == 0 {
		t.Skip("这份存档里没有账号，跳过角色解码检查")
	}

	// 2) 角色行：state 是 BLOB JSON、created_at 是整数微秒。
	rows, err = db.Query(ctx, Same(`SELECT id,account_id,wire_id,name,profession,state,created_at FROM characters
		 WHERE deleted_at IS NULL ORDER BY wire_id`).Op("读取角色列表"))
	if err != nil {
		t.Fatalf("读取角色列表失败：%v", err)
	}
	checked := 0
	for rows.Next() {
		var (
			id, account int64
			wire        int
			name        string
			profession  int
			state       json.RawMessage
			createdAt   time.Time
		)
		if err := rows.Scan(&id, &account, &wire, &name, &profession, &state, &createdAt); err != nil {
			t.Fatalf("角色行解码失败（state/created_at 的形状是 SQLite 档最容易踩的地方）：%v", err)
		}
		if len(state) == 0 || !json.Valid(state) {
			t.Fatalf("角色 %d 的 state 不是有效 JSON（读到的前 40 字节：%q）", id, truncate(state, 40))
		}
		if createdAt.IsZero() {
			t.Fatalf("角色 %d 的 created_at 解成了零值时间（整数微秒没有被驱动换算）", id)
		}
		checked++
	}
	rows.Close()
	if err := rows.Err(); err != nil {
		t.Fatalf("角色列表迭代失败：%v", err)
	}
	if checked == 0 {
		t.Skip("这份存档里没有角色，跳过")
	}
	t.Logf("SQLite 存档读取通过：%d 个账号，%d 个角色", accounts, checked)
}

// TestSQLiteSnapshotDoesNotTouchOriginal 钉住"快照只读、绝不动原档"。
//
// 判据是 checkpoint 的指纹：主文件大小（checkpoint 会把 WAL 的页写回去，大小/内容就变了）、
// -wal 大小与是否还在（checkpoint 之后它会被截成 0 或直接删掉）。不比 mtime：服务端自己
// 每写一笔都在更新 -wal/-shm 的 mtime，那和"我们动了存档"是两回事，只会让用例随机红。
func TestSQLiteSnapshotDoesNotTouchOriginal(t *testing.T) {
	save := realSavePath(t)
	if save == "" {
		t.Skip("本机没有可用的 SQLite 存档，跳过（设 GM_SQLITE_SAVE 指向一份存档即可运行）")
	}
	before := statSidecars(t, save)
	dst := filepath.Join(t.TempDir(), "dfolan.sqlite3")
	snapshotSave(t, save, dst)
	after := statSidecars(t, save)
	for i := range before {
		if before[i] != after[i] {
			t.Fatalf("快照动了原档（checkpoint 的痕迹）：%s\n before %+v\n after  %+v", save, before[i], after[i])
		}
	}
	if fi, err := os.Stat(dst); err != nil || fi.Size() == 0 {
		t.Fatalf("快照没落成文件：err=%v", err)
	}
}

// TestSQLiteSnapshotIncludesUncheckpointedWAL 钉住**回归本身**：WAL 里还没 checkpoint 的
// 改动必须进快照，而"只抄主文件"那条路必须拿不到它。
//
// 为什么需要这条（真存档那两条用例用的是别人的现场，说明不了机制）：这里自己造一份
// "改动都还躺在 -wal 里"的库。要点：
//   - 夹具很小，自动 checkpoint（默认 1000 页）不会触发；`defer writer.Close()` 在函数
//     返回前不会执行（关连接时 SQLite 会顺手 checkpoint 并删掉 -wal）—— 所以读快照那几步
//     里 -wal 一定还在；
//   - 实测（modernc.org/sqlite v1.59.0 + 本机）：这种情况下主文件只有 4096 字节的空头，
//     sqlite_master 里**一项都没有** —— 连表结构都还在 -wal 里。这正是活存档可能的样子，
//     也正是旧用例"只抄主文件"会报 `database disk image is malformed` 的原因。
//
// 回归判据（两种都实测过会红）：
//   - 把 snapshotSave 退回"按字节复制主文件" ⇒ 快照读不出 characters 表；
//   - 给只读连接加上 immutable=1（它会无视 -wal）⇒ 同样读不出。
func TestSQLiteSnapshotIncludesUncheckpointedWAL(t *testing.T) {
	dir := t.TempDir()
	live := filepath.Join(dir, "live.sqlite3")

	// 与服务端同一个 DSN：WAL 模式 + BEGIN IMMEDIATE。
	writer, err := sql.Open(sqliteDriverName, sqliteDSN(live, 2000))
	if err != nil {
		t.Fatalf("建库失败：%v", err)
	}
	defer writer.Close()
	exec := func(stmt string) {
		t.Helper()
		if _, err := writer.Exec(stmt); err != nil {
			t.Fatalf("%s 失败：%v", stmt, err)
		}
	}
	exec(`CREATE TABLE characters(id INTEGER PRIMARY KEY, state TEXT)`)
	exec(`INSERT INTO characters(id,state) VALUES(1,'v1')`)
	exec(`PRAGMA user_version = 1`)
	exec(`INSERT INTO characters(id,state) VALUES(2,'v2')`)
	exec(`PRAGMA user_version = 2`)
	if fi, err := os.Stat(live + "-wal"); err != nil || fi.Size() == 0 {
		t.Fatalf("本用例的前提不成立（%s 不存在或为空）：err=%v", live+"-wal", err)
	}

	snap := filepath.Join(dir, "snapshot.sqlite3")
	snapshotSave(t, live, snap)

	// ① 快照必须与活库同一视野：2 行、uv=2（含只在 -wal 里的那一笔）。
	if version, rows := versionAndRows(t, snap); version != 2 || rows != 2 {
		t.Fatalf("快照读出来 uv=%d rows=%d，want uv=2 rows=2 —— WAL 里未 checkpoint 的改动"+
			"被漏掉了（快照必须走 VACUUM INTO 读 -wal，不能只抄主文件；immutable=1 同样会漏）", version, rows)
	}
	if version, rows := versionAndRows(t, live); version != 2 || rows != 2 {
		t.Fatalf("活库读出来 uv=%d rows=%d，want uv=2 rows=2：夹具的前提不成立", version, rows)
	}

	// ② 快照必须能被 GM 的真实打开路径接受（结构校验要过）—— 这是"快照真的可用"的最终判据。
	opened, err := Open(context.Background(), Config{Driver: DriverSQLite, SQLitePath: snap})
	if err != nil {
		t.Fatalf("快照走 dbx.Open 打不开：%v", err)
	}
	var n int
	if err := opened.QueryRow(context.Background(), Same(`SELECT count(*) FROM characters`)).
		Scan(&n); err != nil {
		opened.Close()
		t.Fatalf("快照里读角色表失败：%v", err)
	}
	opened.Close()
	if n != 2 {
		t.Fatalf("快照里 characters 有 %d 行，want 2", n)
	}

	// ③ 反面：旧做法（只抄主文件、不管 -wal）留下的副本里连表都还没有。
	// 这一条把"为什么必须做快照"钉在案上：WAL 型活库的主文件可以只有空头。
	shallow := filepath.Join(dir, "shallow.sqlite3")
	raw, err := os.ReadFile(live)
	if err != nil {
		t.Fatalf("读主文件失败：%v", err)
	}
	if err := os.WriteFile(shallow, raw, 0o600); err != nil {
		t.Fatalf("写副本失败：%v", err)
	}
	if _, err := Open(context.Background(), Config{Driver: DriverSQLite, SQLitePath: shallow}); err == nil {
		t.Fatalf("只抄主文件的副本竟然被 dbx.Open 接受了：说明夹具里那笔改动已经被 checkpoint 进主文件，" +
			"这条用例的前提不成立")
	}
}

// versionAndRows 读出 user_version 与 characters 行数（走 sqliteReadonlyDSN，会读 -wal）。
func versionAndRows(t *testing.T, path string) (int, int) {
	t.Helper()
	db, err := sql.Open(sqliteDriverName, sqliteReadonlyDSN(path))
	if err != nil {
		t.Fatalf("只读打开 %s 失败：%v", path, err)
	}
	defer db.Close()
	db.SetMaxOpenConns(1)
	var version, rows int
	if err := db.QueryRow(`PRAGMA user_version`).Scan(&version); err != nil {
		t.Fatalf("读 %s 的 user_version 失败：%v", path, err)
	}
	if err := db.QueryRow(`SELECT count(*) FROM characters`).Scan(&rows); err != nil {
		t.Fatalf("数 %s 的行数失败：%v", path, err)
	}
	return version, rows
}

// TestSQLiteWriteTransaction 验证写事务：BEGIN IMMEDIATE（DSN _txlock）下写一句、
// 读回、提交；并在提交后用 now() 表达式与整数微秒比较。
func TestSQLiteWriteTransaction(t *testing.T) {
	db := openFixture(t, `CREATE TABLE admin_grants(
 grant_id TEXT PRIMARY KEY, request BLOB NOT NULL, created_at TIMESTAMP NOT NULL)`)
	defer db.Close()
	ctx := context.Background()
	tx, err := db.Begin(ctx)
	if err != nil {
		t.Fatalf("开事务失败：%v", err)
	}
	if _, err := tx.Exec(ctx, PGOnly("写审计行").
		Lite(`INSERT INTO admin_grants(grant_id,request,created_at)
		       VALUES(?1,?2,(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)))`), "g1", []byte(`{"a":1}`)); err != nil {
		t.Fatalf("写审计行失败：%v", err)
	}
	if err := tx.Commit(ctx); err != nil {
		t.Fatalf("提交失败：%v", err)
	}

	var at time.Time
	var request json.RawMessage
	if err := db.QueryRow(ctx, PGOnly("读审计行").
		Lite(`SELECT created_at,request FROM admin_grants WHERE grant_id=?1`), "g1").Scan(&at, &request); err != nil {
		t.Fatalf("读审计行失败：%v", err)
	}
	if at.IsZero() || time.Since(at) > time.Hour {
		t.Fatalf("created_at 不是刚写进去的时间：%v", at)
	}
	if string(request) != `{"a":1}` {
		t.Fatalf("JSON 往返被改坏：%s", request)
	}

	// 幂等键冲突必须走「0 行受影响」，这是重复发放不重复给钱的判据。
	res, err := db.Exec(ctx, PGOnly("幂等写入").
		Lite(`INSERT INTO admin_grants(grant_id,request,created_at)
		       VALUES(?1,?2,(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))) ON CONFLICT (grant_id) DO NOTHING`), "g1", []byte(`{"a":1}`))
	if err != nil {
		t.Fatalf("幂等写入失败：%v", err)
	}
	if n := res.RowsAffected(); n != 0 {
		t.Fatalf("重复的 grant_id 应当 0 行受影响，实际 n=%d", n)
	}
}

// TestSQLiteGuardLease 验证 SQLite 档的管理租约：拿到就占住（文件内容是自己的 pid），
// 释放后文件消失；被别人（模拟服务端）持有时编辑一侧放行、服务一侧拒绝。
func TestSQLiteGuardLease(t *testing.T) {
	db := openFixture(t, `CREATE TABLE guard_fixture(id INTEGER PRIMARY KEY)`)
	defer db.Close()
	raw := db.(*sqliteDB)
	ctx := context.Background()

	release, err := db.HoldAdminGuard(ctx, true)
	if err != nil {
		t.Fatalf("编辑侧取租约失败：%v", err)
	}
	holder, held := raw.LeaseHolder()
	if !held || holder != os.Getpid() {
		t.Fatalf("租约应为自己持有：holder=%d held=%v", holder, held)
	}
	// 服务侧（editing=false）此时必须被拒绝：这正是「游戏服务起不来」的那层保护。
	if _, err := db.HoldAdminGuard(ctx, false); err == nil {
		t.Fatal("租约被持有时，服务侧必须拒绝")
	}
	release()
	if _, held := raw.LeaseHolder(); held {
		t.Fatal("释放后租约不应再有效")
	}

	// 模拟服务端持有：写一个别人的 pid，编辑侧必须放行（尽力互斥）。
	if err := os.WriteFile(raw.guardPath(), []byte("999999"), 0o600); err != nil {
		t.Fatalf("伪造租约失败：%v", err)
	}
	releaseAgain, err := db.HoldAdminGuard(ctx, true)
	if err != nil {
		t.Fatalf("服务端持有时编辑侧应放行：%v", err)
	}
	releaseAgain()
	// 放行不等于占了租约：那份属于「服务端」的租约还在原地。
	if _, held := raw.LeaseHolder(); !held {
		t.Fatal("放行写入不应动别人的租约")
	}
	// 服务端退出（删掉自己的租约）之后，服务侧才该能取到。
	if err := os.Remove(raw.guardPath()); err != nil {
		t.Fatalf("清除伪造租约失败：%v", err)
	}
	if _, err := db.HoldAdminGuard(ctx, false); err != nil {
		t.Fatalf("租约清空后服务侧应能取到：%v", err)
	}
}

// --- 测试脚手架 ---

// openFixture 建一份最小 SQLite 存档（带 GM 要求的 characters 表，好让 openSQLite
// 的结构校验通过），然后走 dbx.Open 打开，保证测的是真实打开路径。
func openFixture(t *testing.T, ddl string) DB {
	t.Helper()
	path := filepath.Join(t.TempDir(), "fixture.sqlite3")
	raw, err := sql.Open(sqliteDriverName, sqliteDSN(path, 2000))
	if err != nil {
		t.Fatalf("建脚手架库失败：%v", err)
	}
	stmts := []string{
		`CREATE TABLE characters(id INTEGER PRIMARY KEY, config_version TEXT)`,
		ddl,
	}
	for _, s := range stmts {
		if s == "" {
			continue
		}
		if _, err := raw.Exec(s); err != nil {
			raw.Close()
			t.Fatalf("执行脚手架 DDL 失败（%s）：%v", s, err)
		}
	}
	raw.Close()
	db, err := Open(context.Background(), Config{Driver: DriverSQLite, SQLitePath: path})
	if err != nil {
		t.Fatalf("打开脚手架库失败：%v", err)
	}
	return db
}

// realSavePath 找一份真实的 SQLite 存档：优先环境变量，其次本机整合包里的默认位置。
func realSavePath(t *testing.T) string {
	t.Helper()
	if p := os.Getenv("GM_SQLITE_SAVE"); p != "" {
		return p
	}
	for _, p := range []string{
		`C:\Game\dof\115us\115\server\work\dfo-lan\runtime\storage\dfolan.sqlite3`,
	} {
		if fi, err := os.Stat(p); err == nil && !fi.IsDir() && fi.Size() > 0 {
			return p
		}
	}
	return ""
}

// snapshotSave 把 src 存档做成一份**一致**的快照写到 dst，src 全程只读、一个字节都不改。
//
// 为什么是 VACUUM INTO 而不是"复制主文件 + 两个 sidecar"：
//   - 活存档是 WAL 模式，最新改动可能整段还躺在 -wal 里（本机真存档：主文件 737,280 B、
//     未 checkpoint 的 -wal 3,044,712 B）。只抄主文件得到的是残档，实测打开就报
//     "database disk image is malformed"；
//   - "三个文件一起抄"也不是快照：抄的中间服务端还在提交，三个文件来自三个时刻，
//     照样能拼出一份不一致的库。它只有在服务端停着的时候才成立，而测试不能假设这一点；
//   - VACUUM INTO 是 SQLite 自己的在线备份语义（VACUUM 一个读事务里把整库、含 WAL 里已提交
//     的部分，重新写成一份新文件），不需要先 checkpoint，也不会留下半个文件。服务端
//     internal/database/sync.go 的备份就是这条路 —— 两处用同一个做法，读出来的才是同一份档。
//
// 打开方式必须是 sqliteReadonlyDSN（mode=ro，**不能**加 immutable）：只读句柄不会
// checkpoint、不会截断 -wal，但会老实读 -wal，这正是"读出来的状态与主文件一致"的前提。
// 反过来，immutable=1 会让 SQLite 无视 -wal（实测 v1.59.0），快照会静默丢掉最近的改动。
// VACUUM INTO 的目标必须是**不存在**的文件，dst 由调用方给的临时路径保证这一点。
func snapshotSave(t *testing.T, src, dst string) {
	t.Helper()
	ctx := context.Background()
	ro, err := sql.Open(sqliteDriverName, sqliteReadonlyDSN(src))
	if err != nil {
		t.Fatalf("只读打开存档失败（%s）：%v", src, err)
	}
	defer ro.Close()
	ro.SetMaxOpenConns(1)
	// VACUUM INTO 不接受绑定参数，路径只能进 SQL 字面量：转成斜杠并转义单引号。
	stmt := "VACUUM INTO '" + strings.ReplaceAll(filepath.ToSlash(dst), "'", "''") + "'"
	if _, err := ro.ExecContext(ctx, stmt); err != nil {
		t.Fatalf("给存档做快照失败（%s → %s）：%v", src, dst, err)
	}
	if fi, err := os.Stat(dst); err != nil || fi.Size() == 0 {
		t.Fatalf("快照没有产出可用的文件（%s）：err=%v", dst, err)
	}
	// 快照自身必须是完整可读的库；这里顺手做一次一致性校验，免得把残档交给后面的用例。
	if got := pragmaText(t, dst, "PRAGMA integrity_check"); got != "ok" {
		t.Fatalf("快照的 PRAGMA integrity_check = %q（存档 %s 的快照不一致）", got, src)
	}
}

// pragmaText 执行一条返回单列单行的 PRAGMA 并把结果当文本读出来。
func pragmaText(t *testing.T, path, stmt string) string {
	t.Helper()
	var out string
	ro, err := sql.Open(sqliteDriverName, sqliteReadonlyDSN(path))
	if err != nil {
		t.Fatalf("只读打开 %s 失败：%v", path, err)
	}
	defer ro.Close()
	ro.SetMaxOpenConns(1)
	if err := ro.QueryRow(stmt).Scan(&out); err != nil {
		t.Fatalf("%s 在 %s 上失败：%v", stmt, path, err)
	}
	return out
}

// saveSidecarStat 是主文件与 -wal/-shm 的可观测状态。
//
// 为什么不比 mtime：服务端自己每写一笔就会更新 -wal/-shm 的 mtime，那和"我们动了存档"
// 是两回事，会把用例变成随机红。checkpoint 的指纹在这三项上：主文件大小（会被写回）、
// -wal 大小（会被截成 0 或直接删除）、-wal 是否还在。
type saveSidecarStat struct {
	name  string
	size  int64
	exist bool
}

// statSidecars 记下库文件与它的 -wal/-shm 的大小与存在性（sidecar 可能不存在，也照样记）。
func statSidecars(t *testing.T, path string) []saveSidecarStat {
	t.Helper()
	out := make([]saveSidecarStat, 0, 3)
	for _, p := range []string{path, path + "-wal", path + "-shm"} {
		st := saveSidecarStat{name: filepath.Base(p)}
		if fi, err := os.Stat(p); err == nil {
			st.exist, st.size = true, fi.Size()
		}
		out = append(out, st)
	}
	return out
}

func truncate(b []byte, n int) []byte {
	if len(b) <= n {
		return b
	}
	return b[:n]
}
