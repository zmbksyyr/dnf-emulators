package dbx

import (
	"context"
	"database/sql"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"time"

	// 注册 "sqlite" 驱动。modernc.org/sqlite 是纯 Go 实现，所以 CGO 仍然是关的、
	// 发布物仍然可以只有一个 exe —— 与服务端 internal/database/sqlite.go 同一个理由。
	_ "modernc.org/sqlite"
)

// SQLite 实现。
//
// 与服务端的约定必须逐条对齐，否则 GM 看到的库和服务端打开的库就是两回事：
//   - 时间列是**整数微秒**（DDL 默认值就是 julianday 表达式），靠驱动参数
//     _inttotime=1 + _time_integer_format=unix_micro 在读写两侧换算成 time.Time；
//   - JSON 列是 BLOB（DDL 用 json_valid/json_type 约束），参数以 []byte 传入传出，
//     这样 json.RawMessage 两个方向都成立（服务端 sql/sqlite/queries/core.sql 的 D14/D24）；
//   - 没有行锁：写事务靠 _txlock=immediate 串行化，SQL 里不能再出现 FOR UPDATE；
//   - 外键默认是关的，服务端在 DSN 里打开，GM 也要打开（否则 GM 能写坏引用完整性）。
type sqliteDB struct {
	db     *sql.DB
	engine string
	// path 是库文件绝对路径：管理租约就在它旁边（<path>.admin-guard），
	// 与库文件绑定，两者不会走散。
	path string
}

const sqliteDriverName = "sqlite"

// sqliteDSN 拼连接串。
//
// 取值是照抄服务端 sqliteDSN 的（docs/sqlite-dual-engine-design.md §5.1）：这些参数是
// 存档兼容性的一部分，两个实现用同一份 local.json 打开同一个文件时不能各设一套。
// 手工拼接而不是走 url.Values：驱动自己解析这段 query，把 journal_mode(WAL) 里的括号
// 百分号编码之后，SQLite 收到的就不是同一个值了。
// SQLiteDSN 返回打开某个库文件时要用的连接串（与 openSQLite 内部走的是同一个函数）。
//
// 对外暴露的原因是**夹具与诊断工具必须用同一套参数打开**：少了 `_inttotime=1` /
// `_time_integer_format=unix_micro`，时间列（整数微秒）就会以 int64 回来并扫描失败；
// 少了 `_dqs=0`，双引号字符串字面量就不会被当成错误。这些参数是存档兼容性的一部分，
// 任何地方各写一套都会制造出「GM 读得到、工具读不到」这类假象。
func SQLiteDSN(path string, busyTimeoutMS int) string { return sqliteDSN(path, busyTimeoutMS) }

func sqliteURIPath(path string) string {
	slashed := filepath.ToSlash(path)
	if !strings.HasPrefix(slashed, "/") {
		slashed = "/" + slashed // C:/x -> /C:/x，于是 URI 成为 file:///C:/x
	}
	return slashed
}

func sqliteDSN(path string, busyTimeoutMS int) string {
	params := strings.Join([]string{
		// 写事务一律 BEGIN IMMEDIATE：这就是取代 PostgreSQL 每一处 FOR UPDATE 的东西。
		"_txlock=immediate",
		// 有界等待，而不是立刻 SQLITE_BUSY。
		"_busy_timeout=" + strconv.Itoa(busyTimeoutMS),
		// PostgreSQL 有外键约束，SQLite 默认关闭。
		"_foreign_keys=1",
		"_journal_mode=WAL",
		"_synchronous=NORMAL",
		// 时间是整数微秒，与 DDL 默认值和 PostgreSQL timestamptz 的微秒精度一致。
		"_timezone=UTC",
		"_inttotime=1",
		"_time_integer_format=unix_micro",
		// 双引号字符串字面量按语法错误处理，而不是悄悄当成字符串。
		"_dqs=0",
	}, "&")
	return "file://" + sqliteURIPath(path) + "?" + params
}

// sqliteReadonlyDSN 拼一份"只读"的连接串，用来**读**一份库文件而不写它。
//
// 为什么必须有它（而不是拿 sqliteDSN 打开原档）：
//   - sqliteDSN 里带 `_journal_mode=WAL`，那是**写**操作（"把库改成 WAL 模式"），
//     在玩家的存档上跑这一句就是把诊断/快照变成了改动；
//   - 快照路径要的是"读出来的状态与主文件一致"，所以必须允许 SQLite 去读 -wal
//     （未 checkpoint 的改动都在那儿）。这里刻意**不加 immutable=1**：
//     实测（modernc.org/sqlite v1.59.0）immutable=1 会让 SQLite 完全无视 -wal，
//     于是 WAL 型活库读出来的 journal_mode 变成 delete、user_version 回到主文件那一版 ——
//     拿它做快照会**静默漏掉最近的改动**，比报错更危险。
//     服务端 internal/database/sync.go 的 openSQLiteImmutable 用 immutable=1 是对的，
//     因为它的对象是 VACUUM INTO 刚写出来的独立副本（自洽、没有 -wal）；原档不能这么开。
//
// 保留 _timezone/_dqs：只影响解码与语法严格度，与 sqliteDSN 保持一致，免得同一份存档
// 在两处读出来是两回事。
//
// 语义说明（mode=ro 的实际边界）：主库文件与 -wal 全程只读，SQLite 不会 checkpoint、
// 不会截断 -wal；-shm 是共享内存索引，SQLite 可能建它或写它 —— 那是读者之间正常的
// 同步，不属于"改存档"。调用方必须保证读的这段时间里没有别的进程在写（同一个承诺
// 服务端备份路径也有）。
func sqliteReadonlyDSN(path string) string {
	return "file://" + sqliteURIPath(path) + "?mode=ro&_timezone=UTC&_dqs=0"
}

// openSQLite 打开一个**已存在**的 SQLite 存档。
//
// 这里刻意不建库、不建表、不打 application_id 标记：SQLite 档的 schema 由服务端的迁移
// 负责（启动器 internal/storeboot 的注释也是这句话 —— 库文件由服务端首次连接时创建）。
// GM 若自己建一个空库，玩家会得到一个「看起来有存档、其实什么都没有」的文件，而且
// 文件名与服务端约定的一模一样，事后极难分辨。所以缺文件就直接报错，让玩家先启动一次游戏。
func openSQLite(ctx context.Context, c Config) (*sqliteDB, error) {
	if strings.TrimSpace(c.SQLitePath) == "" {
		return nil, fmt.Errorf("未配置 sqlite_path：请在 server/work/dfo-lan/runtime/storage/local.json 里写上 SQLite 存档的绝对路径" +
			"（先启动一次游戏，启动器会自己把这份档写成 SQLite 档）")
	}
	if !sqlitePathIsUsable(c.SQLitePath) {
		return nil, fmt.Errorf("sqlite_path 必须是绝对路径，当前是 %q（相对路径会按进程当前目录解析，GM 与服务端会落到两个地方）", c.SQLitePath)
	}
	path := strings.TrimSpace(c.SQLitePath)
	if fi, err := os.Stat(path); err != nil {
		return nil, fmt.Errorf("SQLite 存档不存在：%s（先启动一次游戏，服务端首次连接时会建库）", path)
	} else if fi.IsDir() {
		return nil, fmt.Errorf("sqlite_path 指向的是目录：%s", path)
	}

	// 两套命名都认，一份 local.json 同时喂给服务端与 GM（服务端 openSQLiteStore 同口径）。
	maxConns := int(c.MaxReadConnections)
	if maxConns <= 0 {
		maxConns = int(c.MaxConnections)
	}
	if maxConns <= 0 {
		maxConns = 4
	}
	busyTimeout := int(c.SQLiteBusyTimeoutMS)
	if busyTimeout <= 0 {
		busyTimeout = int(c.BusyTimeoutMS)
	}
	if busyTimeout <= 0 {
		busyTimeout = 5000
	}

	db, err := sql.Open(sqliteDriverName, sqliteDSN(path, busyTimeout))
	if err != nil {
		return nil, err
	}
	// database/sql 默认不限连接数，而每条连接都有自己的页缓存：不限既浪费内存又放大写冲突。
	db.SetMaxOpenConns(maxConns)
	db.SetMaxIdleConns(maxConns)
	if err = db.PingContext(ctx); err != nil {
		db.Close()
		return nil, err
	}
	out := &sqliteDB{db: db, engine: DriverSQLite, path: path}
	if err = out.requireSchema(ctx, path); err != nil {
		db.Close()
		return nil, err
	}
	return out, nil
}

// requireSchema 确认这个文件真的是服务端建的存档，而不是同名的空文件/别的库。
//
// 判据用 sqlite_master 里的 characters 表：它是任何一档存档都必然存在的第一张表
// （服务端 sql/sqlite/migrations/0001_initial.sql 的 0001_core 段）。缺它就说明这份文件
// 不是本项目的存档，此时宁可报错也不要继续读 —— 继续读只会得到一堆「no such table」。
func (d *sqliteDB) requireSchema(ctx context.Context, path string) error {
	var n int
	err := d.db.QueryRowContext(ctx,
		`SELECT count(*) FROM sqlite_master WHERE type='table' AND name='characters'`).Scan(&n)
	if err != nil {
		return fmt.Errorf("读取 SQLite 存档结构失败：%w", err)
	}
	if n == 0 {
		return fmt.Errorf("这不是本项目的 SQLite 存档（缺少 characters 表）：%s\n"+
			"如果它是刚被创建出来的空文件，请删掉它并先启动一次游戏，让服务端建库", path)
	}
	return nil
}

func (d *sqliteDB) text(q SQL) (string, error) { return q.text() }

func (d *sqliteDB) Engine() string { return d.engine }

func (d *sqliteDB) QueryRow(ctx context.Context, q SQL, args ...any) Row {
	sqlText, err := d.text(q)
	if err != nil {
		return errRow{err}
	}
	return sqlRow{d.db.QueryRowContext(ctx, sqlText, args...)}
}

func (d *sqliteDB) Query(ctx context.Context, q SQL, args ...any) (Rows, error) {
	sqlText, err := d.text(q)
	if err != nil {
		return nil, err
	}
	rows, err := d.db.QueryContext(ctx, sqlText, args...)
	if err != nil {
		return nil, err
	}
	return sqlRows{rows}, nil
}

func (d *sqliteDB) Exec(ctx context.Context, q SQL, args ...any) (Result, error) {
	sqlText, err := d.text(q)
	if err != nil {
		return nil, err
	}
	res, err := d.db.ExecContext(ctx, sqlText, args...)
	if err != nil {
		return nil, err
	}
	// 行数在这里就取出来：取不出来（极端情况下 sql.Result 会报错）就在 Exec 这一层
	// 报给调用方，而不是留到 RowsAffected 里被当成 0 行 —— 见 dbx.Result 的注释。
	n, err := res.RowsAffected()
	if err != nil {
		return nil, err
	}
	return sqlResult{n}, nil
}

func (d *sqliteDB) Begin(ctx context.Context) (Tx, error) {
	tx, err := d.db.BeginTx(ctx, nil)
	if err != nil {
		return nil, err
	}
	return &sqliteTx{tx: tx, engine: d.engine}, nil
}

func (d *sqliteDB) Close() { _ = d.db.Close() }

// 管理租约的两个时间常数，与服务端 sqlite_adapter_manual.go 完全相同。
//
// AdminLeaseTTL 是「多久没续租就不再信任这份租约」；持有者每 AdminLeaseRefresh 续一次，
// 于是余量是六次续租：够长，忙或被挂起的持有者不会被误判成死掉；够短，崩溃不会把管理
// 写入卡到有人注意到为止。
const (
	AdminLeaseTTL     = 60 * time.Second
	adminLeaseRefresh = 10 * time.Second
)

// guardPath：租约文件就在库文件旁边，所以库和它的守卫不可能走散
// （服务端 adminGuardPath 同一条规则，文件名也一致，两边才能互相看见）。
func (d *sqliteDB) guardPath() string { return d.path + ".admin-guard" }

// HoldAdminGuard 用**库文件旁边的租约文件**做互斥，格式与服务端完全一致：
// 文件内容是持有者 pid，mtime 是最后一次续租时间。
//
// 为什么不是空操作（我一开始想省掉它）：SQLite 档下服务端自己在启动时取这份租约
// （TrySharedAdminGuard），它是「游戏服务正在跑」唯一可读的信号；GM 的「背包编辑状态」
// 与写入互斥都建在它上面。照抄同一份文件协议不需要猜任何格式，也就没有「写坏租约让
// 服务端拒绝启动」的风险。
//
// editing=true（GM 写入）沿用 PostgreSQL 侧的「尽力互斥」语义：租约被服务端持有时**放行
// 写入**（单机环境里玩家常常一边开着游戏一边改存档，改完重进角色就能看到），只是不占用
// 租约；拿得到就占住并续租，期间游戏服务起不来。editing=false（游戏服务一侧）拿不到就
// 明确拒绝。
func (d *sqliteDB) HoldAdminGuard(ctx context.Context, editing bool) (func(), error) {
	path := d.guardPath()
	holder, held, age := readLease(path)
	if held {
		if !editing {
			return nil, fmt.Errorf(
				"已有 GM 写入正在进行（SQLite 管理租约文件 %s 由进程 %d 持有，最近一次续租 %s 前）",
				path, holder, age.Round(time.Second))
		}
		// 游戏服务正在运行：放行写入，不占用租约（与 pg 侧 pg_try_advisory_lock 失败同一条路）。
		return func() {}, nil
	}
	if err := createLease(path); err != nil {
		if !editing {
			return nil, err
		}
		// 创建失败但又不是「被别人持有」（例如目录只读）：按尽力互斥放行，写入本身
		// 仍然在 BEGIN IMMEDIATE 事务里，不会写坏文件。
		return func() {}, nil
	}
	stop := make(chan struct{})
	done := make(chan struct{})
	go func() {
		defer close(done)
		ticker := time.NewTicker(adminLeaseRefresh)
		defer ticker.Stop()
		for {
			select {
			case <-stop:
				return
			case <-ticker.C:
				now := time.Now()
				// 续租只是把 mtime 推前；文件被别人删了就什么都不做（不复活它）。
				_ = os.Chtimes(path, now, now)
			}
		}
	}()
	var once sync.Once
	return func() {
		once.Do(func() {
			close(stop)
			<-done
			_ = os.Remove(path)
		})
	}, nil
}

// createLease 用 O_CREATE|O_EXCL 建租约：这一步本身就是互斥点，两个进程只有一个能建成。
func createLease(path string) error {
	file, err := os.OpenFile(path, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o600)
	if err != nil {
		return err
	}
	_, writeErr := file.WriteString(strconv.Itoa(os.Getpid()))
	closeErr := file.Close()
	if writeErr != nil {
		return writeErr
	}
	return closeErr
}

// readLease 读一份租约并判断它还有没有效。
//
// holder 是文件里的 pid（读不到就是 0），held 表示「存在且 60 秒内续过租」，
// age 是距最后一次续租的时间。超过 TTL 的租约视为被遗弃 —— 服务端在同一处会删掉它
// 再重试一次；GM 只读不删（删除是持有者的动作，见 HoldAdminGuard 的注释）。
func readLease(path string) (holder int, held bool, age time.Duration) {
	raw, err := os.ReadFile(path)
	if err != nil {
		return 0, false, 0
	}
	if pid, convErr := strconv.Atoi(strings.TrimSpace(string(raw))); convErr == nil {
		holder = pid
	}
	info, err := os.Stat(path)
	if err != nil {
		return holder, false, 0
	}
	age = time.Since(info.ModTime())
	return holder, age < AdminLeaseTTL, age
}

// LeaseHolder 报告 SQLite 管理租约当前由谁持有：holderPID=0 表示没有租约，
// held=false 表示租约已过期（被遗弃）。GM 用它回答「游戏服务是不是在跑」
// （pg 侧对应的是 pg_locks 里那把咨询锁）。
func (d *sqliteDB) LeaseHolder() (holderPID int, held bool) {
	holder, held, _ := readLease(d.guardPath())
	return holder, held
}

type sqlRow struct{ row *sql.Row }

// Scan 把 database/sql 的「查不到行」换成包的哨兵，与服务端 storageError 的归一化一致。
func (r sqlRow) Scan(dest ...any) error {
	err := r.row.Scan(dest...)
	if errors.Is(err, sql.ErrNoRows) {
		return ErrNoRows
	}
	return err
}

type sqlRows struct{ rows *sql.Rows }

func (r sqlRows) Next() bool             { return r.rows.Next() }
func (r sqlRows) Scan(dest ...any) error { return r.rows.Scan(dest...) }
func (r sqlRows) Err() error             { return r.rows.Err() }
func (r sqlRows) Close()                 { _ = r.rows.Close() }

type sqlResult struct{ n int64 }

func (r sqlResult) RowsAffected() int64 { return r.n }

type sqliteTx struct {
	tx     *sql.Tx
	engine string
}

func (t *sqliteTx) text(q SQL) (string, error) { return q.text() }

func (t *sqliteTx) QueryRow(ctx context.Context, q SQL, args ...any) Row {
	sqlText, err := t.text(q)
	if err != nil {
		return errRow{err}
	}
	return sqlRow{t.tx.QueryRowContext(ctx, sqlText, args...)}
}

func (t *sqliteTx) Query(ctx context.Context, q SQL, args ...any) (Rows, error) {
	sqlText, err := t.text(q)
	if err != nil {
		return nil, err
	}
	rows, err := t.tx.QueryContext(ctx, sqlText, args...)
	if err != nil {
		return nil, err
	}
	return sqlRows{rows}, nil
}

func (t *sqliteTx) Exec(ctx context.Context, q SQL, args ...any) (Result, error) {
	sqlText, err := t.text(q)
	if err != nil {
		return nil, err
	}
	res, err := t.tx.ExecContext(ctx, sqlText, args...)
	if err != nil {
		return nil, err
	}
	n, err := res.RowsAffected()
	if err != nil {
		return nil, err
	}
	return sqlResult{n}, nil
}

func (t *sqliteTx) Commit(context.Context) error   { return t.tx.Commit() }
func (t *sqliteTx) Rollback(context.Context) error { return t.tx.Rollback() }

// Engine 供上层（GM 的启动流程、文案、DDL 分支）在打开前先问一句「这份配置是哪一档」，
// 不必先去连库。
func Engine(c Config) (string, error) { return EngineForConfig(c) }
