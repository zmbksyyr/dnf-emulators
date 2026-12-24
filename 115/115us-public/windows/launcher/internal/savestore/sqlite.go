package savestore

// sqlite.go 是存档读写的**只读**一侧实现。
//
// 这个文件里的每一行都要当成"动玩家存档"来写：连接串只给 mode=ro，SQL 只有
// PRAGMA integrity_check、sqlite_master 查询和 VACUUM INTO 三种，没有一条会写主文件。
// 写路径（替换库文件）只在 import.go 里出现，且必须由调用方先确认会话空闲。

import (
	"database/sql"
	"fmt"
	"os"
	"path/filepath"
	"strings"

	// 注册 "sqlite" 驱动。modernc.org/sqlite 是纯 Go 实现（CGO 仍然关着），
	// 与服务端 internal/database 和 GM internal/dbx 用的是同一个驱动、同一个版本线 ——
	// 三处读同一份存档，"读出来是同一份"才站得住。
	_ "modernc.org/sqlite"
)

// SQLite 是存档包真正依赖的数据库能力（两件事：探一份文件、把一份文件快照到另一处）。
//
// 抽成接口只为让导入流程能被注入假实现做单元测试（例如"替换后复验失败"这条分支）；
// 生产实现就是本文件的 sqliteAdapter。
type SQLite interface {
	// Probe 以只读方式打开一份库文件，返回它的完整性自检结论与表清单。
	Probe(path string) (Probe, error)
	// Snapshot 用 VACUUM INTO 把 src 快照到 dst（dst 必须不存在）。
	Snapshot(src, dst string) error
}

// Probe 是一次只读探查的结果。
type Probe struct {
	// Integrity 是 PRAGMA integrity_check 的全部输出行；健康时恰好一行 "ok"。
	Integrity []string
	// Tables 是 sqlite_master 里的表名集合。
	Tables map[string]bool
	// TableCount 是库里的表总数（诊断用）。
	TableCount int
}

// IntegrityOK 报告完整性自检是否通过。
func (p Probe) IntegrityOK() bool {
	return len(p.Integrity) == 1 && strings.EqualFold(strings.TrimSpace(p.Integrity[0]), "ok")
}

// IntegrityDetail 把自检输出折成一句话（界面与日志共用；最多列 3 行）。
func (p Probe) IntegrityDetail() string {
	if len(p.Integrity) == 0 {
		return "没有拿到自检结论"
	}
	lines := p.Integrity
	if len(lines) > 3 {
		lines = append(append([]string{}, lines[:3]...), fmt.Sprintf("…共 %d 条", len(p.Integrity)))
	}
	return strings.Join(lines, "；")
}

// HasTable 报告库里有没有某张表。
func (p Probe) HasTable(name string) bool { return p.Tables[name] }

// RequiredTableCount 数出必需表里命中了几张。
func (p Probe) RequiredTableCount(required []string) int {
	count := 0
	for _, name := range required {
		if p.HasTable(name) {
			count++
		}
	}
	return count
}

// sqliteDriverName 与 GM / 服务端注册的驱动名一致。
const sqliteDriverName = "sqlite"

// sqliteAdapter 是 SQLite + modernc.org/sqlite 的真实实现。
type sqliteAdapter struct{}

func newSQLiteAdapter() SQLite { return sqliteAdapter{} }

// readonlyDSN 拼一份**只读**连接串，用来读一份库文件而不写它。
//
// 为什么不能拿服务端那份 DSN（带 _journal_mode=WAL）来读：`_journal_mode=WAL` 是**写**操作
// （"把库改成 WAL 模式"），在玩家的存档上跑这一句就把"看一眼"变成了改动。
//
// 这里也刻意**不加 immutable=1**：实测（modernc.org/sqlite v1.59.0）immutable=1 会让 SQLite
// 完全无视 -wal，于是 WAL 型活库读出来的内容回到主文件那一版 —— 用它做快照会**静默漏掉**
// 最近的改动，比报错更危险。服务端 internal/database 的 openSQLiteImmutable 用 immutable=1
// 是对的，因为它的对象是 VACUUM INTO 刚写出来的独立副本（自洽、没有 -wal）。
//
// 边界说明：主库与 -wal 全程只读，SQLite 不会 checkpoint、不会截断 -wal；-shm 是共享内存
// 索引，SQLite 可能建它或写它 —— 那是读者之间正常的同步，不属于"改存档"。
func readonlyDSN(path string) string {
	return "file://" + sqliteURIPath(path) + "?mode=ro&_timezone=UTC&_dqs=0"
}

// sqliteURIPath 把 Windows 路径拼成 file:// URI（C:\a\b → /C:/a/b）。
func sqliteURIPath(path string) string {
	slashed := filepath.ToSlash(path)
	if !strings.HasPrefix(slashed, "/") {
		slashed = "/" + slashed
	}
	return slashed
}

// openReadonly 以只读方式打开一份库文件（调用方负责 Close）。
func openReadonly(path string) (*sql.DB, error) {
	db, err := sql.Open(sqliteDriverName, readonlyDSN(path))
	if err != nil {
		return nil, err
	}
	// 一条只读连接就够，而且连接越少越不容易碰出写行为。
	db.SetMaxOpenConns(1)
	db.SetMaxIdleConns(1)
	if err := db.Ping(); err != nil {
		db.Close()
		return nil, err
	}
	return db, nil
}

// Probe 只读打开一份库文件、跑完整性自检、把表名读出来。
func (sqliteAdapter) Probe(path string) (Probe, error) {
	if !isFile(path) {
		return Probe{}, fmt.Errorf("文件不存在或不是普通文件：%s", path)
	}
	db, err := openReadonly(path)
	if err != nil {
		return Probe{}, err
	}
	defer db.Close()

	probe := Probe{Tables: map[string]bool{}}

	// integrity_check 是只读 PRAGMA：它只扫描库（含 -wal 里已提交的部分），不写任何东西。
	rows, err := db.Query("PRAGMA integrity_check")
	if err != nil {
		return Probe{}, fmt.Errorf("执行 PRAGMA integrity_check 失败：%w", err)
	}
	for rows.Next() {
		var line string
		if err := rows.Scan(&line); err != nil {
			rows.Close()
			return Probe{}, fmt.Errorf("读取 integrity_check 结果失败：%w", err)
		}
		probe.Integrity = append(probe.Integrity, line)
	}
	rows.Close()
	if err := rows.Err(); err != nil {
		return Probe{}, fmt.Errorf("读取 integrity_check 结果失败：%w", err)
	}

	// 表清单：一次 sqlite_master 查询，比逐张表 sqlite_master 探测省事。
	tableRows, err := db.Query(`SELECT name FROM sqlite_master WHERE type='table'`)
	if err != nil {
		return Probe{}, fmt.Errorf("读取存档表清单失败：%w", err)
	}
	defer tableRows.Close()
	for tableRows.Next() {
		var name string
		if err := tableRows.Scan(&name); err != nil {
			return Probe{}, fmt.Errorf("读取存档表清单失败：%w", err)
		}
		probe.Tables[name] = true
		probe.TableCount++
	}
	if err := tableRows.Err(); err != nil {
		return Probe{}, fmt.Errorf("读取存档表清单失败：%w", err)
	}
	return probe, nil
}

// Snapshot 用 VACUUM INTO 把 src 快照成一份**自洽**的新库文件。
//
// 语义与边界（与服务端 internal/database/sync.go 的 backupSQLite 逐条对齐）：
//   - 只读连接（mode=ro）+ VACUUM INTO：源库全程只读，主文件与 -wal 一个字节都不改；
//   - VACUUM INTO 写出来的是"整库重排后的新文件"，因此**天然包含 -wal 里已提交的那部分**，
//     不需要先 checkpoint（先 checkpoint 就是在改活存档，绝对不行）；
//   - 目标文件必须**不存在**：SQLite 对已存在的目标会直接报错。调用方传临时路径即可，
//     这一条同时也保证了"我们不会覆盖玩家已有的文件"。
func (sqliteAdapter) Snapshot(src, dst string) error {
	if _, err := os.Stat(dst); err == nil {
		return fmt.Errorf("快照目标已存在：%s（VACUUM INTO 只写不存在的文件，请换一个名字）", dst)
	} else if !os.IsNotExist(err) {
		return fmt.Errorf("检查快照目标失败：%w", err)
	}
	if err := os.MkdirAll(filepath.Dir(dst), 0o755); err != nil {
		return fmt.Errorf("创建快照目录失败：%w", err)
	}

	db, err := openReadonly(src)
	if err != nil {
		return fmt.Errorf("以只读方式打开存档失败：%w", err)
	}
	defer db.Close()

	// VACUUM INTO 不接受绑定参数，路径只能进 SQL 字面量：转成斜杠并转义单引号。
	stmt := "VACUUM INTO " + quoteLiteral(filepath.ToSlash(dst))
	if _, err := db.Exec(stmt); err != nil {
		return fmt.Errorf("快照失败（VACUUM INTO %s）：%w", dst, err)
	}
	return nil
}

// quoteLiteral 把一个字符串放进 SQL 单引号里。
func quoteLiteral(text string) string { return "'" + strings.ReplaceAll(text, "'", "''") + "'" }

// isFile 报告路径是不是一个存在的普通文件。
func isFile(path string) bool {
	info, err := os.Stat(path)
	return err == nil && !info.IsDir()
}

// quoteIdent 把标识符放进双引号里（只用于测试读行数那条语句）。
func quoteIdent(name string) string {
	return `"` + strings.ReplaceAll(name, `"`, `""`) + `"`
}
