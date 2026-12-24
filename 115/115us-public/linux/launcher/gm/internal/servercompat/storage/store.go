package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"encoding/json"
	"errors"
	"os"
	"time"
)

// Config 就是 dbx.Config：GM 的存储配置与启动器、服务端读的是同一份
// runtime/storage/local.json，字段名必须逐字一致（driver / sqlite_path /
// max_connections / busy_timeout_ms……），所以这里用别名而不是再抄一遍结构体 —— 抄一遍
// 就意味着将来多一个会漂移的地方。
type Config = dbx.Config

// LoadConfig 读一份存储配置。
//
// BOM 要剥掉：Windows 编辑器默认写 UTF-8 BOM。服务端 LoadConfig 同样处理，理由也一样：
// 不剥 BOM 时解析会以 `invalid character 'ï' looking for beginning of value` 失败，
// 到了玩家那里表现为「GM 打不开存档」（2026-10-05）。
func LoadConfig(path string) (Config, error) {
	var c Config
	b, e := os.ReadFile(path)
	if e != nil {
		return c, e
	}
	b = bytesTrimBOM(b)
	e = json.Unmarshal(b, &c)
	return c, e
}

// utf8BOM 是 Windows 编辑器写在 UTF-8 配置前面的字节序标记。
var utf8BOM = []byte{0xEF, 0xBB, 0xBF}

func bytesTrimBOM(b []byte) []byte {
	if len(b) >= 3 && b[0] == utf8BOM[0] && b[1] == utf8BOM[1] && b[2] == utf8BOM[2] {
		return b[3:]
	}
	return b
}

// Store 是 GM 的存储句柄。
//
// 它只持有引擎中立的 dbx.DB，而 dbx 现在只有 SQLite 一个实现。以前这里是一个
// PostgreSQL 连接池，于是 SQLite 档（启动器的默认档）下 GM 连打开都做不到。
type Store struct {
	DB dbx.DB
}

// Open 按配置打开存储：引擎判定是 dbx.EngineForConfig，现在只有 SQLite 一个答案。
func Open(ctx context.Context, c Config) (*Store, error) {
	db, err := dbx.Open(ctx, c)
	if err != nil {
		return nil, err
	}
	return &Store{DB: db}, nil
}

// IsSQLite 报告当前是不是 SQLite 档。本版本只有一个引擎，所以它恒为 true；保留这个方法
// 是因为它读起来仍然比 `Engine() == dbx.DriverSQLite` 直白，而 SQLite 档的 schema 由服务端
// 的迁移负责（启动器 internal/storeboot 的注释也是这句话）。
func (s *Store) IsSQLite() bool { return s.DB.Engine() == dbx.DriverSQLite }

// Engine 报告当前档位名，供文案与日志使用；本版本恒为 "sqlite"。
func (s *Store) Engine() string { return s.DB.Engine() }

func (s *Store) NameExists(ctx context.Context, name string) (bool, error) {
	var exists bool
	err := s.DB.QueryRow(ctx, dbx.Portable(
		`SELECT EXISTS(SELECT 1 FROM characters WHERE lower(name)=lower($1))`).
		Op("按名字查角色是否存在"), name).Scan(&exists)
	return exists, err
}
func (s *Store) Close() { s.DB.Close() }
func (s *Store) Migrate(ctx context.Context) error {
	// SQLite 档没有「建表/迁移」这一步：schema 由服务端的 SQLite 迁移一次建全
	// （服务端 openSQLiteStore 就是这么做的）。GM 只读写已存在的存档，
	// 所以这里无事可做。
	return nil
}
func (s *Store) DevelopmentAccount(ctx context.Context, name string) (int64, error) {
	var id int64
	// SQLite 没有布尔字面量的「类型」，true 只是 1 的同义词（3.23+ 认这个关键字）；
	// 服务端 sqlite 版本这里写的就是 1，GM 跟着写 1，两边逐字一致。
	e := s.DB.QueryRow(ctx, dbx.PGOnly("创建开发账号").Lite(`INSERT INTO accounts(username,development_only) VALUES(?1,1) ON CONFLICT(username) DO UPDATE SET username=EXCLUDED.username WHERE accounts.development_only RETURNING id`), name).Scan(&id)
	return id, e
}

type Character struct {
	ID            int64
	AccountID     int64
	WireID        uint16
	Name          string
	Profession    byte
	Request       []byte
	ConfigVersion string
	State         json.RawMessage
	CreatedAt     time.Time
}

func (s *Store) CreateCharacter(ctx context.Context, c Character, maxCharacters int) (Character, error) {
	if maxCharacters < 1 || maxCharacters > 65534 || c.Name == "" || c.ConfigVersion == "" || !json.Valid(c.State) {
		return c, errors.New("invalid character or missing initial configuration")
	}
	tx, e := s.DB.Begin(ctx)
	if e != nil {
		return c, e
	}
	defer tx.Rollback(ctx)
	var account int64
	// FOR UPDATE 在 SQLite 里没有对应语法：写事务由 DSN 的 _txlock=immediate
	// 串行化（BEGIN IMMEDIATE），所以 SQLite 分支去掉这个词，谓词一字不改。
	if e = tx.QueryRow(ctx, dbx.PGOnly("独占读账号行").Lite(`SELECT id FROM accounts WHERE id=?1`), c.AccountID).Scan(&account); e != nil {
		return c, e
	}
	var n, next int
	if e = tx.QueryRow(ctx, dbx.Portable(`SELECT count(*) FILTER (WHERE deleted_at IS NULL),coalesce(max(wire_id),0)+1 FROM characters WHERE account_id=$1`).
		Op("统计角色位"), account).Scan(&n, &next); e != nil {
		return c, e
	}
	if n >= maxCharacters || next > 65534 {
		return c, errors.New("character slots full")
	}
	c.WireID = uint16(next)
	e = tx.QueryRow(ctx, dbx.Portable(`INSERT INTO characters(account_id,wire_id,name,profession,create_request,config_version,state) VALUES($1,$2,$3,$4,$5,$6,$7) RETURNING id,created_at`).
		Op("建角色"), account, next, c.Name, c.Profession, c.Request, c.ConfigVersion, c.State).Scan(&c.ID, &c.CreatedAt)
	if e != nil {
		return c, e
	}
	if e = tx.Commit(ctx); e != nil {
		return c, e
	}
	return c, nil
}
func (s *Store) Characters(ctx context.Context, account int64) ([]Character, error) {
	rows, e := s.DB.Query(ctx, dbx.Portable(`SELECT id,account_id,wire_id,name,profession,create_request,config_version,state,created_at FROM characters WHERE account_id=$1 AND deleted_at IS NULL ORDER BY wire_id`).
		Op("读取角色列表"), account)
	if e != nil {
		return nil, e
	}
	defer rows.Close()
	out := []Character{}
	for rows.Next() {
		var c Character
		if e = rows.Scan(&c.ID, &c.AccountID, &c.WireID, &c.Name, &c.Profession, &c.Request, &c.ConfigVersion, &c.State, &c.CreatedAt); e != nil {
			return nil, e
		}
		out = append(out, c)
	}
	return out, rows.Err()
}
