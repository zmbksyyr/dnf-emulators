// Package dbx 是 GM 的数据库访问层：**只支持 SQLite**。
//
// PostgreSQL 档已从 GM 中整体移除（产品决策：启动器永远只落 SQLite 档的 local.json），
// 所以这一层不再做引擎判定后的分叉，也不会再把 PostgreSQL 原文当作「权威版本」保存。
//
// 为什么语句仍然是 SQL 值而不是裸字符串
//
// 以前这里是「一套接口、两个实现」，每条语句用 SQL{PG, Lite} 成对给出。PG 侧删掉之后
// 保留 SQL 值的理由变成另外两条：
//   - 方言差异是语义级的（时间列是整数微秒、JSON 在 BLOB 列、没有行锁/序列、
//     GREATEST 要写 max()），把「看起来像 SQL 的字符串」随手塞进查询是这类 bug 的温床；
//   - 有些能力在 GM 里**只有 PostgreSQL 实现**（历史上没做 SQLite 移植）。这类语句现在由
//     PGOnly(op) 显式标记，跑到它们时给出「该操作在 SQLite 档下尚未实现」的明确报错，
//     而不是静默失败或把方言不对的语句交给 SQLite 去跑。
//
// 口径来源：服务端 server/work/dfo-lan 的 SQLite 存档（sql/sqlite/migrations/*.sql 与
// sql/sqlite/queries/*.sql）是唯一的权威；GM 的每条语句都对它校对。
package dbx

import (
	"context"
	"errors"
	"fmt"
	"path/filepath"
	"strings"
)

// DriverSQLite 是唯一的引擎名。
//
// 常量名保留「Driver」前缀是为了让 37 个调用点继续读得通（Store.IsSQLite、日志、
// sqlite_path 的报错文案都靠它）。local.json 里的 driver 字段也仍然只认这个值。
const DriverSQLite = "sqlite"

// ErrNoRows 是「查不到行」的统一哨兵。
//
// database/sql 报 sql.ErrNoRows，本包在 sqlite.go 里把它换成 ErrNoRows，
// 于是上层只认一个（服务端 storageError / isNoRows 是同一套做法的 Go 版）。
var ErrNoRows = errors.New("no rows in result set")

// SQL 是一条待执行的语句。
//
// 字段刻意不导出：构建语句只能走 Same(...) / Portable(...) / SQLiteOnly(...) /
// PGOnly(...) / .Op(...) / .Lite(...)，这样「这条语句到底能不能在 SQLite 上跑」就永远是
// 显式的，不会有人顺手塞一段方言不对的裸字符串进去。
//
//   - sqliteText 是要执行的 SQLite 语句（?1..?N 显式编号占位符）；
//   - op 是这条语句做什么（中文短语），只用于「本档没有实现」时的报错，
//     让玩家知道是哪个功能不能用；
//   - unimplemented 表示「这条能力在 GM 里没有 SQLite 实现」（见 PGOnly）：它与
//     sqliteText 为空是同一件事的两种说法，显式记一个标记是为了让「空文本」不会被误读成
//     「这条语句是空操作」。
type SQL struct {
	sqliteText    string
	op            string
	unimplemented bool
}

// Same 声明一条没有任何方言差异、也没有占位符的语句。
//
// 只适用于两个方向都确实逐字成立的语句（例如
// `SELECT id,username FROM accounts ORDER BY id`）。拿不准的语句应该用 Portable(...)
// 或者写清楚它的 SQLite 形态。
func Same(sqlText string) SQL { return SQL{sqliteText: sqlText} }

// Portable 声明一条「方言相同、只是占位符写法不同」的语句。
//
// $1..$N 在**构造时**就换成 SQLite 的 ?N 显式编号形式（见 sqlitePlaceholders）：
// 编号含义不变，参数顺序也不用重排，所以调用点看到的仍然是 PG 风格的原文，
// 而真正执行的字符串就是今天 SQLite 档跑的那一条（逐字节相同）。
//
// 用错这个名字的后果是响亮的、不会静默写坏数据：PostgreSQL 专属写法在 SQLite 上要么是
// 语法错误（FOR UPDATE、`::` 转型、`@>`）、要么是 no such function（now、GREATEST），
// 都会变成界面上一条错误，而不是一个看起来成功的写入。
func Portable(sqlText string) SQL { return SQL{sqliteText: sqlitePlaceholders(sqlText)} }

// SQLiteOnly 声明一条只有 SQLite 有对应实现、而且**调用点必须先按档位分叉**的语句。
//
// 典型例子是邮件编号预分配：SQLite 没有序列，要改成推进 `sqlite_sequence`
// （服务端 internal/database/sqlite_adapter_manual.go 的 NextMailID 就是这套读改写）。
// op 是面向玩家的功能名，只用于报错文案。
func SQLiteOnly(op, lite string) SQL { return SQL{op: op, sqliteText: lite} }

// PGOnly 声明一条**GM 里没有 SQLite 实现**的语句，只带功能名，不带任何 SQL 文本。
//
// 这些语句历史上只有 PostgreSQL 分支（迁移期的 PG(...)），在 SQLite 档下从来就没有
// 可执行的形态：跑到它们时给出「该操作在 SQLite 档下尚未实现」的明确报错，而不是把
// PostgreSQL 原文丢给 SQLite（那只会得到 no such function，或者更糟的、
// 看起来成功其实写错的语句）。
//
// 给一条 PGOnly 语句补 .Lite(text) 就等于把它移植过来：Lite 会清掉未实现标记。
func PGOnly(op string) SQL { return SQL{op: op, unimplemented: true} }

// Op 给语句起一个面向玩家的中文功能名，只影响「未实现」时的报错文案。
func (q SQL) Op(op string) SQL { q.op = op; return q }

// Lite 给语句补上 SQLite 实现（?1..?N 占位符，参数顺序与原文的 $1..$N 一致）。
func (q SQL) Lite(lite string) SQL {
	q.sqliteText = lite
	q.unimplemented = false
	return q
}

// text 返回要执行的语句文本；本档没有实现时返回错误。
func (q SQL) text() (string, error) {
	if q.unimplemented || strings.TrimSpace(q.sqliteText) == "" {
		op := q.op
		if op == "" {
			op = "该操作"
		}
		return "", fmt.Errorf("%s 在 SQLite 档下尚未实现", op)
	}
	return q.sqliteText, nil
}

// sqlitePlaceholders 把 PostgreSQL 风格的 $1..$N 占位符换成 SQLite 的 ?N 显式编号形式。
//
// 为什么是 ?N 而不是 ?：?N 自带编号，SQLite 按 N 绑定参数，于是参数切片与 $1..$N 完全同序，
// 不需要任何重排 —— 顺序一旦需要重排，每条语句都会多一个出错的机会。
//
// 只改单引号字符串**之外**的 $ 加数字。SQL 里的字符串字面量可能含有 $（例如 LIKE '$%'），
// 那些必须原样保留；单引号内连续两个单引号是转义的单引号，不能误判成字符串结束；`--` 行注释与
// `/* */` 块注释里的 $ 也一并保留 —— 注释里的 $2 改成 ?2 虽然不影响执行，但会让
// 「SQLite 语句与移植前的原文逐字一致」这条可核对的性质凭空多出噪音。
func sqlitePlaceholders(pg string) string {
	var b strings.Builder
	b.Grow(len(pg))
	inLiteral := false
	for i := 0; i < len(pg); i++ {
		c := pg[i]
		if inLiteral {
			b.WriteByte(c)
			if c == '\'' {
				if i+1 < len(pg) && pg[i+1] == '\'' {
					// 转义的单引号：字符串还在继续。
					b.WriteByte(pg[i+1])
					i++
					continue
				}
				inLiteral = false
			}
			continue
		}
		switch {
		case c == '\'':
			inLiteral = true
			b.WriteByte(c)
		case c == '-' && i+1 < len(pg) && pg[i+1] == '-':
			for ; i < len(pg) && pg[i] != '\n'; i++ {
				b.WriteByte(pg[i])
			}
			if i < len(pg) {
				b.WriteByte(pg[i])
			}
		case c == '/' && i+1 < len(pg) && pg[i+1] == '*':
			b.WriteString("/*")
			i += 2
			for ; i < len(pg); i++ {
				if pg[i] == '*' && i+1 < len(pg) && pg[i+1] == '/' {
					b.WriteString("*/")
					i++
					break
				}
				b.WriteByte(pg[i])
			}
		case c == '$' && i+1 < len(pg) && pg[i+1] >= '0' && pg[i+1] <= '9':
			b.WriteByte('?')
		default:
			b.WriteByte(c)
		}
	}
	return b.String()
}

// Row / Rows / Result 是 database/sql 形状的最小集合。
type Row interface {
	Scan(dest ...any) error
}

type Rows interface {
	Next() bool
	Scan(dest ...any) error
	Err() error
	Close()
}

// Result 只暴露 GM 用到的东西：影响行数。
//
// 为什么没有 error：database/sql 的 RowsAffected 会报错。这个错误**在 Exec 那一层就已经
// 取出来并返回了**（见 sqlite.go 的 Exec）：调用方按惯例一定会检查 Exec 的 error，所以
// 错误不会丢；反而避免了「计数失败被当成 0 行」这种危险写法 —— 0 行在这份代码里正是
// 「这笔发放已经记过账，别再发一次」的判据，把计数失败读成 0 会让重复发放被静默放过。
type Result interface {
	RowsAffected() int64
}

// Querier 是事务内外通用的一组查询方法。
//
// 方法签名沿用 GM 一直以来的 Query/QueryRow/Exec 形状（移植期的调用点不必改写形状），
// 只是把语句参数从 string 换成 SQL：每一处调用点都被编译器逼着做一次
// 「这条语句的 SQLite 形态在哪」的决定。
type Querier interface {
	QueryRow(ctx context.Context, q SQL, args ...any) Row
	Query(ctx context.Context, q SQL, args ...any) (Rows, error)
	Exec(ctx context.Context, q SQL, args ...any) (Result, error)
}

type Tx interface {
	Querier
	Commit(ctx context.Context) error
	Rollback(ctx context.Context) error
}

type DB interface {
	Querier
	Begin(ctx context.Context) (Tx, error)
	// HoldAdminGuard 让离线管理与游戏会话互斥：只用库文件旁边的租约文件实现
	// （见 sqlite.go）。
	HoldAdminGuard(ctx context.Context, editing bool) (func(), error)
	// Engine 报告当前档位名。本包只剩下 "sqlite" 一个取值，保留这个方法是为了让
	// 上层（文案、日志、Store.IsSQLite）不必改写形状。
	Engine() string
	Close()
}

// Config 是 local.json 里 GM 需要的字段。
//
// 字段名与 JSON 键一一对应，并且**同时接受两套命名**（sqlite_busy_timeout_ms 与
// busy_timeout_ms、max_connections 与 max_read_connections），口径与服务端 Config 相同：
// 一份 local.json 要能同时喂给服务端、启动器和 GM。PostgreSQL 时代的两个字段
// （点名的 DSN 与 schema）已随 PG 支持一起删除；文件里若还留着它们，
// 只是被忽略，不会再有任何代码去读。
type Config struct {
	Driver              string `json:"driver,omitempty"`
	ApplicationName     string `json:"application_name,omitempty"`
	MaxConnections      int32  `json:"max_connections"`
	SQLitePath          string `json:"sqlite_path,omitempty"`
	SQLiteBusyTimeoutMS int32  `json:"sqlite_busy_timeout_ms,omitempty"`
	BusyTimeoutMS       int32  `json:"busy_timeout_ms,omitempty"`
	MaxReadConnections  int32  `json:"max_read_connections,omitempty"`
}

// EngineForConfig 判定一份配置用哪个引擎。
//
// 现在只有一个答案：SQLite。函数保留下来是因为调用点（GM 启动流程、文案、测试）需要
// 一个统一的、会校验 driver 字段的入口 —— 与其让三处各自写 `driver == "sqlite"`，
// 不如让它们都问这里。
//
// driver 字段仍然被校验：写错引擎名（`mysql`、`sqlite3`）会明确报错，而不是悄悄退回
// SQLite。历史上唯一的另一个引擎名（`postgres`）现在也不再接受 —— 本版本已移除
// PostgreSQL 支持，读到它只能说明这份 local.json 是旧的或手改过的，此时宁可报错，
// 也不要「按 SQLite 打开一份没有 sqlite_path 的配置」而给出一个看不懂的失败。
func EngineForConfig(c Config) (string, error) {
	if driver := strings.ToLower(strings.TrimSpace(c.Driver)); driver != "" {
		if driver == DriverSQLite {
			return DriverSQLite, nil
		}
		if driver == legacyPostgresDriver {
			return "", fmt.Errorf("本版本的 GM 已移除 PostgreSQL 支持（local.json 里仍写着 driver=%q）："+
				"请用启动器切回默认的 SQLite 档，它会重写 driver 与 sqlite_path", c.Driver)
		}
		return "", fmt.Errorf("未知的存储引擎 %q（本版本只认 %s）", c.Driver, DriverSQLite)
	}
	// 没写 driver：local.json 里的 sqlite_path 是唯一的读法（启动器给自己落的档总是写显式
	// driver，所以走到这条的只有人手写的文件）。sqlite_path 缺失由 openSQLite 报「未配置
	// sqlite_path」，那是一条能照着修的报错，比在这里发明一个库要安全。
	return DriverSQLite, nil
}

// legacyPostgresDriver 是 local.json 里被移除的那个引擎名，只用于给出一条可照着修的报错。
const legacyPostgresDriver = "postgres"

// CollectRows 把行集读成一个切片（引擎中立版的行集收集器）。
func CollectRows[T any](rows Rows, fn func(Row) (T, error)) ([]T, error) {
	var out []T
	defer rows.Close()
	for rows.Next() {
		v, err := fn(rows)
		if err != nil {
			return nil, err
		}
		out = append(out, v)
	}
	return out, rows.Err()
}

// errRow 让「本档没有实现」也能沿着 QueryRow 的形状报出来：QueryRow 本身不返回 error，
// 错误在 Scan 时才出现，所以这里给一个 Scan 必错的 Row。
type errRow struct{ err error }

func (r errRow) Scan(...any) error { return r.err }

// ErrRow 供各包在「这条语句在本档下没有实现」时构造一个必错的 Row。
func ErrRow(err error) Row { return errRow{err: err} }

// Open 按配置打开 SQLite 存档。
//
// 选路走 EngineForConfig，所以 driver 字段的校验与报错口径只有一处。
func Open(ctx context.Context, c Config) (DB, error) {
	if _, err := EngineForConfig(c); err != nil {
		return nil, err
	}
	// 注意别把带类型的 nil 装进接口：那样调用方 err != nil 判断会失效。
	db, err := openSQLite(ctx, c)
	if err != nil {
		return nil, err
	}
	return db, nil
}

// LeaseHolder 报告 SQLite 档的管理租约现状：holderPID 是租约文件里的持有者 pid，
// held 表示这份租约还在有效期内。
//
// GM 用它回答「游戏服务是不是在跑」：SQLite 档下服务端启动时会取这份租约并持续续租。
func LeaseHolder(db DB) (holderPID int, held bool, ok bool) {
	reporter, isLeaseDB := db.(interface{ LeaseHolder() (int, bool) })
	if !isLeaseDB {
		return 0, false, false
	}
	holderPID, held = reporter.LeaseHolder()
	return holderPID, held, true
}

// sqlitePathIsUsable 说明为什么 SQLite 档要求绝对路径：相对路径会按进程当前目录解析，
// 而 GM 的当前目录是整合包根、服务端的是 server/，同一个相对路径会落在两个地方，
// 且不会有任何报错。服务端 openSQLiteStore 用的是同一条判据。
func sqlitePathIsUsable(path string) bool {
	trimmed := strings.TrimSpace(path)
	return trimmed != "" && filepath.IsAbs(trimmed)
}
