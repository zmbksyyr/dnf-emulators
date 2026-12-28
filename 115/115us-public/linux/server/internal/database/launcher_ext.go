// [115US-NEW:launcher-admin] 二开新增（上游基线无此文件）
package database

import (
	"context"
	"database/sql"
	"encoding/json"
	"errors"
	"fmt"
	"strconv"
	"strings"
	"time"
)

// LauncherStore provides SQL surfaces for the 5051 web admin / launcher API.
// It holds a second connection to the same SQLite file (WAL mode) so the
// GM dashboard and the game server can safely coexist.
type LauncherStore struct {
	db *sql.DB
}

// OpenLauncherStore opens a new pooled connection to the same SQLite file used
// by the game engine.
func OpenLauncherStore(ctx context.Context, cfg Config) (*LauncherStore, error) {
	busy := int(cfg.SQLiteBusyTimeoutMS)
	if busy <= 0 {
		busy = 5000
	}
	db, err := openSQLite(ctx, cfg.SQLitePath, 2, busy)
	if err != nil {
		return nil, fmt.Errorf("open launcher store: %w", err)
	}
	return &LauncherStore{db: db}, nil
}

// Close releases the connection pool.
func (l *LauncherStore) Close() {
	l.db.Close()
}

// MigrateLauncher creates the tables used by the 5051 admin panel.
func (l *LauncherStore) MigrateLauncher(ctx context.Context) error {
	schema := `
CREATE TABLE IF NOT EXISTS gm_sub_accounts (
 id INTEGER PRIMARY KEY AUTOINCREMENT,
 username TEXT NOT NULL UNIQUE,
 password_hash TEXT NOT NULL,
 gm_scope TEXT NOT NULL DEFAULT '',
 granted_by TEXT NOT NULL DEFAULT '',
 created_at TIMESTAMP NOT NULL DEFAULT (CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)),
 revoked_at TIMESTAMP
);

CREATE TABLE IF NOT EXISTS cdk_batches (
 id INTEGER PRIMARY KEY AUTOINCREMENT,
 name TEXT NOT NULL,
 reward_json TEXT NOT NULL CHECK(json_valid(reward_json)),
 count INTEGER NOT NULL DEFAULT 0,
 used_count INTEGER NOT NULL DEFAULT 0,
 created_by TEXT NOT NULL DEFAULT '',
 created_at TIMESTAMP NOT NULL DEFAULT (CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))
);

CREATE TABLE IF NOT EXISTS cdk_codes (
 id INTEGER PRIMARY KEY AUTOINCREMENT,
 batch_id BIGINT NOT NULL REFERENCES cdk_batches(id),
 code TEXT NOT NULL UNIQUE,
 status TEXT NOT NULL DEFAULT 'unused' CHECK(status IN ('unused','used','disabled')),
 used_by TEXT NOT NULL DEFAULT '',
 used_at TIMESTAMP
);
CREATE INDEX IF NOT EXISTS cdk_codes_batch_idx ON cdk_codes(batch_id, status);

CREATE TABLE IF NOT EXISTS cdk_redemptions (
 id INTEGER PRIMARY KEY AUTOINCREMENT,
 code TEXT NOT NULL,
 account_id BIGINT NOT NULL,
 character_id BIGINT NOT NULL,
 reward_json TEXT NOT NULL,
 redeemed_at TIMESTAMP NOT NULL DEFAULT (CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))
);

CREATE TABLE IF NOT EXISTS launcher_announcement (
 id INTEGER PRIMARY KEY CHECK(id=1),
 content TEXT NOT NULL DEFAULT '',
 updated_by TEXT NOT NULL DEFAULT '',
 updated_at TIMESTAMP NOT NULL DEFAULT (CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))
);

CREATE TABLE IF NOT EXISTS bug_reports (
 id INTEGER PRIMARY KEY AUTOINCREMENT,
 username TEXT NOT NULL,
 account_id INTEGER NOT NULL DEFAULT 0,
 character_name TEXT NOT NULL DEFAULT '',
 title TEXT NOT NULL,
 category TEXT NOT NULL DEFAULT 'bug',
 severity TEXT NOT NULL DEFAULT 'medium',
 body TEXT NOT NULL,
 screenshot TEXT NOT NULL DEFAULT '',
 status TEXT NOT NULL DEFAULT 'open',
 resolution TEXT NOT NULL DEFAULT '',
 resolved_by TEXT NOT NULL DEFAULT '',
 resolved_at TIMESTAMP,
 created_at TIMESTAMP NOT NULL DEFAULT (CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)),
 CHECK(category IN ('bug','suggestion','question','feature')),
 CHECK(severity IN ('low','medium','high','critical')),
 CHECK(status IN ('open','resolved','closed'))
);`
	if _, err := l.db.ExecContext(ctx, schema); err != nil {
		return fmt.Errorf("launcher migration: %w", err)
	}
	// A21 对齐：为既有表增量补列（旧数据零迁移）。
	type colSpec struct{ table, column, ddl string }
	for _, c := range []colSpec{
		{"cdk_batches", "note", "note TEXT NOT NULL DEFAULT ''"},
		{"cdk_batches", "enabled", "enabled INTEGER NOT NULL DEFAULT 1"},
		{"cdk_batches", "mail_title", "mail_title TEXT NOT NULL DEFAULT ''"},
		{"cdk_batches", "gold", "gold BIGINT NOT NULL DEFAULT 0"},
		{"cdk_batches", "cera", "cera BIGINT NOT NULL DEFAULT 0"},
		{"cdk_batches", "max_uses", "max_uses INTEGER NOT NULL DEFAULT 1"},
		{"cdk_batches", "per_account", "per_account INTEGER NOT NULL DEFAULT 0"},
		{"cdk_batches", "per_character", "per_character INTEGER NOT NULL DEFAULT 0"},
		{"cdk_batches", "valid_from", "valid_from TIMESTAMP NULL"},
		{"cdk_batches", "valid_to", "valid_to TIMESTAMP NULL"},
		{"cdk_batches", "min_level", "min_level INTEGER NOT NULL DEFAULT 0"},
		{"cdk_batches", "max_level", "max_level INTEGER NOT NULL DEFAULT 0"},
		{"cdk_batches", "jobs", "jobs TEXT NOT NULL DEFAULT ''"},
		{"cdk_batches", "announce_mode", "announce_mode INTEGER NOT NULL DEFAULT 0"},
		{"cdk_batches", "announce_style", "announce_style INTEGER NOT NULL DEFAULT 0"},
		{"cdk_batches", "announce_text", "announce_text TEXT NOT NULL DEFAULT ''"},
		{"cdk_batches", "code_prefix", "code_prefix TEXT NOT NULL DEFAULT ''"},
		{"cdk_batches", "code_suffix", "code_suffix TEXT NOT NULL DEFAULT ''"},
		{"cdk_batches", "random_len", "random_len INTEGER NOT NULL DEFAULT 16"},
		{"cdk_batches", "group_size", "group_size INTEGER NOT NULL DEFAULT 4"},
		{"cdk_batches", "charset", "charset INTEGER NOT NULL DEFAULT 0"},
		{"cdk_codes", "uses", "uses INTEGER NOT NULL DEFAULT 0"},
		{"cdk_redemptions", "batch_id", "batch_id BIGINT NOT NULL DEFAULT 0"},
		// 登录器进游戏票据：登录成功签发，CMD1 票据段（payload 第 5 段）的签发源。
		// 网关侧第一版不做票据强校验，先落库备查/后续强校验用（login_identity.go）。
		{"accounts", "login_ticket", "login_ticket TEXT NOT NULL DEFAULT ''"},
		// Bug 反馈账号化：记录出问题的角色名，旧库增量补列（2026-10-20）。
		{"bug_reports", "character_name", "character_name TEXT NOT NULL DEFAULT ''"},
	} {
		if err := l.ensureColumn(ctx, c.table, c.column, c.ddl); err != nil {
			return fmt.Errorf("launcher migration add column %s.%s: %w", c.table, c.column, err)
		}
	}
	indexes := []string{
		`CREATE INDEX IF NOT EXISTS cdk_redemptions_code_idx ON cdk_redemptions(code)`,
		`CREATE INDEX IF NOT EXISTS cdk_redemptions_batch_account_idx ON cdk_redemptions(batch_id, account_id)`,
		`CREATE INDEX IF NOT EXISTS cdk_redemptions_batch_character_idx ON cdk_redemptions(batch_id, character_id)`,
		`CREATE INDEX IF NOT EXISTS bug_reports_status_idx ON bug_reports(status)`,
		`CREATE INDEX IF NOT EXISTS bug_reports_created_idx ON bug_reports(created_at DESC)`,
		// 玩家端「我的反馈」按账号查询走这个索引。
		`CREATE INDEX IF NOT EXISTS bug_reports_account_idx ON bug_reports(account_id)`,
	}
	for _, sql := range indexes {
		if _, err := l.db.ExecContext(ctx, sql); err != nil {
			return fmt.Errorf("launcher migration index: %w", err)
		}
	}
	return l.MigrateWardrobe(ctx)
}

// ensureColumn 在表上按需补列：先查 PRAGMA table_info，缺列才 ALTER TABLE ADD COLUMN。
// SQLite 不支持 ADD COLUMN IF NOT EXISTS，必须显式检测以兼容既有库。
func (l *LauncherStore) ensureColumn(ctx context.Context, table, column, ddl string) error {
	rows, err := l.db.QueryContext(ctx, `PRAGMA table_info(`+table+`)`)
	if err != nil {
		return err
	}
	defer rows.Close()
	found := false
	for rows.Next() {
		var cid int
		var name, ctype string
		var notnull, pk int
		var dflt any
		if err := rows.Scan(&cid, &name, &ctype, &notnull, &dflt, &pk); err != nil {
			return err
		}
		if strings.EqualFold(name, column) {
			found = true
			break
		}
	}
	if err := rows.Err(); err != nil {
		return err
	}
	if found {
		return nil
	}
	_, err = l.db.ExecContext(ctx, `ALTER TABLE `+table+` ADD COLUMN `+ddl)
	return err
}

// ---------- Accounts ----------

// FindAccount looks up a game account by username (development_only stays 1
// so the game server continues to accept the account).
func (l *LauncherStore) FindAccount(ctx context.Context, username string) (id int64, passwordHash string, found bool, err error) {
	row := l.db.QueryRowContext(ctx,
		`SELECT id, COALESCE(password_hash,'') FROM accounts WHERE username=?`, username)
	err = row.Scan(&id, &passwordHash)
	if errors.Is(err, sql.ErrNoRows) {
		return 0, "", false, nil
	}
	if err != nil {
		return 0, "", false, err
	}
	return id, passwordHash, true, nil
}

// CreateLauncherAccount inserts a new account with password_hash (development_only=1).
func (l *LauncherStore) CreateLauncherAccount(ctx context.Context, username, passwordHash string) (int64, error) {
	res, err := l.db.ExecContext(ctx,
		`INSERT INTO accounts(username, password_hash, development_only) VALUES(?,?,1)`,
		username, passwordHash)
	if err != nil {
		return 0, err
	}
	return res.LastInsertId()
}

// UpdateAccountPassword sets the password hash on an existing account.
func (l *LauncherStore) UpdateAccountPassword(ctx context.Context, username, passwordHash string) error {
	_, err := l.db.ExecContext(ctx,
		`UPDATE accounts SET password_hash=? WHERE username=?`, passwordHash, username)
	return err
}

// SetAccountTicket 记录登录器登录成功时签发的进游戏票据（32 hex）。
// 票据由登录器塞进 DFO.exe payload 第 5 段，客户端经 CMD1 原样上报网关。
func (l *LauncherStore) SetAccountTicket(ctx context.Context, username, ticket string) error {
	_, err := l.db.ExecContext(ctx,
		`UPDATE accounts SET login_ticket=? WHERE username=?`, ticket, username)
	return err
}

// SetVerifiedAccountTicket updates only the account whose credentials were verified.
func (l *LauncherStore) SetVerifiedAccountTicket(ctx context.Context, id int64, username, passwordHash, ticket string) (bool, error) {
	res, err := l.db.ExecContext(ctx, `UPDATE accounts SET login_ticket=? WHERE id=? AND username=? AND password_hash=?`, ticket, id, username, passwordHash)
	if err != nil {
		return false, err
	}
	n, err := res.RowsAffected()
	return n == 1, err
}

// LauncherAccount is a projection of the accounts table with admin metadata.
type LauncherAccount struct {
	ID          int64     `json:"id"`
	Username    string    `json:"username"`
	HasPassword bool      `json:"has_password"`
	CreatedAt   time.Time `json:"created_at"`
	CharCount   int       `json:"char_count"`
	IsSubGM     bool      `json:"is_sub_gm"`
}

// ListLauncherAccounts returns all accounts ordered by id desc.
func (l *LauncherStore) ListLauncherAccounts(ctx context.Context) ([]LauncherAccount, error) {
	rows, err := l.db.QueryContext(ctx, `
SELECT a.id, a.username, COALESCE(a.password_hash,'')!='' AS has_password, a.created_at,
       (SELECT COUNT(*) FROM characters c WHERE c.account_id=a.id AND c.deleted_at IS NULL) AS char_count,
       EXISTS(SELECT 1 FROM gm_sub_accounts s WHERE s.username=a.username AND s.revoked_at IS NULL) AS is_sub_gm
FROM accounts a
ORDER BY a.id DESC`)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var out []LauncherAccount
	for rows.Next() {
		var a LauncherAccount
		if err := rows.Scan(&a.ID, &a.Username, &a.HasPassword, &a.CreatedAt, &a.CharCount, &a.IsSubGM); err != nil {
			return nil, err
		}
		out = append(out, a)
	}
	return out, rows.Err()
}

// ---------- Sub GM ----------

// SubGM is an authorized junior GM account.
type SubGM struct {
	Username  string    `json:"username"`
	Scope     string    `json:"scope"`
	GrantedBy string    `json:"granted_by"`
	CreatedAt time.Time `json:"created_at"`
	Active    bool      `json:"active"`
}

// GrantSubGM inserts or reactivates a sub-GM row.
func (l *LauncherStore) GrantSubGM(ctx context.Context, username, passwordHash, scope, grantedBy string) error {
	_, err := l.db.ExecContext(ctx, `
INSERT INTO gm_sub_accounts(username, password_hash, gm_scope, granted_by, revoked_at)
VALUES(?,?,?,?,NULL)
ON CONFLICT(username) DO UPDATE SET
 password_hash=excluded.password_hash,
 gm_scope=excluded.gm_scope,
 granted_by=excluded.granted_by,
 revoked_at=NULL`,
		username, passwordHash, scope, grantedBy)
	return err
}

// RevokeSubGM soft-deletes the sub-GM row.
func (l *LauncherStore) RevokeSubGM(ctx context.Context, username string) error {
	_, err := l.db.ExecContext(ctx,
		`UPDATE gm_sub_accounts SET revoked_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) WHERE username=? AND revoked_at IS NULL`,
		username)
	return err
}

// FindSubGM returns active sub-GM credentials.
func (l *LauncherStore) FindSubGM(ctx context.Context, username string) (passwordHash, scope string, active bool, err error) {
	row := l.db.QueryRowContext(ctx,
		`SELECT password_hash, gm_scope FROM gm_sub_accounts WHERE username=? AND revoked_at IS NULL`,
		username)
	err = row.Scan(&passwordHash, &scope)
	if errors.Is(err, sql.ErrNoRows) {
		return "", "", false, nil
	}
	if err != nil {
		return "", "", false, err
	}
	return passwordHash, scope, true, nil
}

// ListSubGMs returns all sub-GM rows.
func (l *LauncherStore) ListSubGMs(ctx context.Context) ([]SubGM, error) {
	rows, err := l.db.QueryContext(ctx,
		`SELECT username, gm_scope, granted_by, created_at, revoked_at IS NULL FROM gm_sub_accounts ORDER BY id`)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var out []SubGM
	for rows.Next() {
		var s SubGM
		var active int
		if err := rows.Scan(&s.Username, &s.Scope, &s.GrantedBy, &s.CreatedAt, &active); err != nil {
			return nil, err
		}
		s.Active = active != 0
		out = append(out, s)
	}
	return out, rows.Err()
}

// ---------- CDK ----------

// CDKReward is one item/e-mail reward inside a batch.
type CDKReward struct {
	Template int64  `json:"template"`
	Amount   int64  `json:"amount"`
	Title    string `json:"title"`
	Body     string `json:"body"`
}

// CDKBatch groups rewards with a set of generated codes.
type CDKBatch struct {
	ID        int64       `json:"id"`
	Name      string      `json:"name"`
	Rewards   []CDKReward `json:"rewards"`
	Count     int         `json:"count"`
	UsedCount int         `json:"used_count"`
	CreatedBy string      `json:"created_by"`
	CreatedAt time.Time   `json:"created_at"`
	// A21 对齐字段
	Note          string     `json:"note"`
	Enabled       bool       `json:"enabled"`
	MailTitle     string     `json:"mail_title"`
	Gold          int64      `json:"gold"`
	Cera          int64      `json:"cera"`
	MaxUses       int        `json:"max_uses"`
	PerAccount    int        `json:"per_account"`
	PerCharacter  int        `json:"per_character"`
	ValidFrom     *time.Time `json:"valid_from"`
	ValidTo       *time.Time `json:"valid_to"`
	MinLevel      int        `json:"min_level"`
	MaxLevel      int        `json:"max_level"`
	Jobs          string     `json:"jobs"` // 逗号分隔职业号，空=不限
	AnnounceMode  int        `json:"announce_mode"`
	AnnounceStyle int        `json:"announce_style"`
	AnnounceText  string     `json:"announce_text"`
	CodePrefix    string     `json:"code_prefix"`
	CodeSuffix    string     `json:"code_suffix"`
	RandomLen     int        `json:"random_len"`
	GroupSize     int        `json:"group_size"`
	Charset       int        `json:"charset"`
}

// CDKCode is a single generated code.
type CDKCode struct {
	ID      int64      `json:"id"`
	BatchID int64      `json:"batch_id"`
	Code    string     `json:"code"`
	Status  string     `json:"status"`
	UsedBy  string     `json:"used_by"`
	UsedAt  *time.Time `json:"used_at"`
	Uses    int        `json:"uses"`
}

// CDKRedemption is one redemption record for the audit/查询列表.
type CDKRedemption struct {
	ID          int64       `json:"id"`
	BatchID     int64       `json:"batch_id"`
	Code        string      `json:"code"`
	AccountID   int64       `json:"account_id"`
	Account     string      `json:"account"`
	CharacterID int64       `json:"character_id"`
	Character   string      `json:"character"`
	Rewards     []CDKReward `json:"rewards"`
	RedeemedAt  time.Time   `json:"redeemed_at"`
}

// CreateCDKBatch inserts a batch (含全部 A21 字段) and its codes in one transaction.
// codes 由调用方按批次码格式预生成。
func (l *LauncherStore) CreateCDKBatch(ctx context.Context, b *CDKBatch, codes []string, createdBy string) (int64, error) {
	raw, err := json.Marshal(b.Rewards)
	if err != nil {
		return 0, err
	}
	tx, err := l.db.BeginTx(ctx, nil)
	if err != nil {
		return 0, err
	}
	defer tx.Rollback()

	res, err := tx.ExecContext(ctx, `
INSERT INTO cdk_batches(
 name, reward_json, count, created_by,
 note, enabled, mail_title, gold, cera,
 max_uses, per_account, per_character,
 valid_from, valid_to, min_level, max_level, jobs,
 announce_mode, announce_style, announce_text,
 code_prefix, code_suffix, random_len, group_size, charset
) VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)`,
		b.Name, string(raw), len(codes), createdBy,
		b.Note, boolToInt(b.Enabled), b.MailTitle, b.Gold, b.Cera,
		b.MaxUses, b.PerAccount, b.PerCharacter,
		b.ValidFrom, b.ValidTo, b.MinLevel, b.MaxLevel, b.Jobs,
		b.AnnounceMode, b.AnnounceStyle, b.AnnounceText,
		b.CodePrefix, b.CodeSuffix, b.RandomLen, b.GroupSize, b.Charset,
	)
	if err != nil {
		return 0, err
	}
	batchID, _ := res.LastInsertId()
	if err := insertCDKCodes(ctx, tx, batchID, codes); err != nil {
		return 0, err
	}
	if err := tx.Commit(); err != nil {
		return 0, err
	}
	return batchID, nil
}

// insertCDKCodes 把一批码插入 cdk_codes（在既有事务里）。UNIQUE 冲突即整体失败。
func insertCDKCodes(ctx context.Context, tx *sql.Tx, batchID int64, codes []string) error {
	stmt, err := tx.PrepareContext(ctx, `INSERT INTO cdk_codes(batch_id, code) VALUES(?,?)`)
	if err != nil {
		return err
	}
	defer stmt.Close()
	for _, c := range codes {
		if _, err := stmt.ExecContext(ctx, batchID, c); err != nil {
			return fmt.Errorf("插入码 %q 失败（可能重复）: %w", c, err)
		}
	}
	return nil
}

// AppendCDKCodes 向已有批次追加生成码，同步增加 count。
func (l *LauncherStore) AppendCDKCodes(ctx context.Context, batchID int64, codes []string) error {
	tx, err := l.db.BeginTx(ctx, nil)
	if err != nil {
		return err
	}
	defer tx.Rollback()
	if err := insertCDKCodes(ctx, tx, batchID, codes); err != nil {
		return err
	}
	if _, err := tx.ExecContext(ctx, `UPDATE cdk_batches SET count=count+? WHERE id=?`, len(codes), batchID); err != nil {
		return err
	}
	return tx.Commit()
}

// ImportCDKCodes 导入自定义码；UNIQUE 冲突跳过并返回 skipped 数。
func (l *LauncherStore) ImportCDKCodes(ctx context.Context, batchID int64, codes []string) (inserted, skipped int, err error) {
	tx, err := l.db.BeginTx(ctx, nil)
	if err != nil {
		return 0, 0, err
	}
	defer tx.Rollback()
	stmt, err := tx.PrepareContext(ctx, `INSERT OR IGNORE INTO cdk_codes(batch_id, code) VALUES(?,?)`)
	if err != nil {
		return 0, 0, err
	}
	defer stmt.Close()
	for _, c := range codes {
		res, e := stmt.ExecContext(ctx, batchID, c)
		if e != nil {
			return inserted, skipped, e
		}
		n, _ := res.RowsAffected()
		if n == 0 {
			skipped++
		} else {
			inserted++
		}
	}
	if inserted > 0 {
		if _, err := tx.ExecContext(ctx, `UPDATE cdk_batches SET count=count+? WHERE id=?`, inserted, batchID); err != nil {
			return inserted, skipped, err
		}
	}
	if err := tx.Commit(); err != nil {
		return 0, 0, err
	}
	return inserted, skipped, nil
}

// ToggleCDKBatch 启用/停用批次。
func (l *LauncherStore) ToggleCDKBatch(ctx context.Context, batchID int64, enabled bool) error {
	_, err := l.db.ExecContext(ctx, `UPDATE cdk_batches SET enabled=? WHERE id=?`, boolToInt(enabled), batchID)
	return err
}

// DeleteCDKBatch 删除批次（无兑换记录时）。有兑换记录则拒绝（保留审计）。
func (l *LauncherStore) DeleteCDKBatch(ctx context.Context, batchID int64) error {
	tx, err := l.db.BeginTx(ctx, nil)
	if err != nil {
		return err
	}
	defer tx.Rollback()
	var redCnt int
	if err := tx.QueryRowContext(ctx, `SELECT COUNT(*) FROM cdk_redemptions WHERE batch_id=?`, batchID).Scan(&redCnt); err != nil {
		return err
	}
	if redCnt > 0 {
		return fmt.Errorf("批次已有 %d 条兑换记录，不能删除（只能停用）", redCnt)
	}
	if _, err := tx.ExecContext(ctx, `DELETE FROM cdk_codes WHERE batch_id=?`, batchID); err != nil {
		return err
	}
	if _, err := tx.ExecContext(ctx, `DELETE FROM cdk_batches WHERE id=?`, batchID); err != nil {
		return err
	}
	return tx.Commit()
}

// GetCDKBatch 读单个批次详情。
func (l *LauncherStore) GetCDKBatch(ctx context.Context, batchID int64) (*CDKBatch, error) {
	row := l.db.QueryRowContext(ctx, `
SELECT id, name, reward_json, count, used_count, created_by, created_at,
       note, enabled, mail_title, gold, cera, max_uses, per_account, per_character,
       valid_from, valid_to, min_level, max_level, jobs,
       announce_mode, announce_style, announce_text,
       code_prefix, code_suffix, random_len, group_size, charset
FROM cdk_batches WHERE id=?`, batchID)
	return scanCDKBatch(row)
}

func scanCDKBatch(row *sql.Row) (*CDKBatch, error) {
	var b CDKBatch
	var raw []byte
	var enabled int
	var validFrom, validTo sql.NullTime
	err := row.Scan(
		&b.ID, &b.Name, &raw, &b.Count, &b.UsedCount, &b.CreatedBy, &b.CreatedAt,
		&b.Note, &enabled, &b.MailTitle, &b.Gold, &b.Cera, &b.MaxUses, &b.PerAccount, &b.PerCharacter,
		&validFrom, &validTo, &b.MinLevel, &b.MaxLevel, &b.Jobs,
		&b.AnnounceMode, &b.AnnounceStyle, &b.AnnounceText,
		&b.CodePrefix, &b.CodeSuffix, &b.RandomLen, &b.GroupSize, &b.Charset,
	)
	if err != nil {
		return nil, err
	}
	b.Enabled = enabled != 0
	if validFrom.Valid {
		b.ValidFrom = &validFrom.Time
	}
	if validTo.Valid {
		b.ValidTo = &validTo.Time
	}
	_ = json.Unmarshal(raw, &b.Rewards)
	return &b, nil
}

// ListCDKBatches returns all batches (含全部 A21 字段).
func (l *LauncherStore) ListCDKBatches(ctx context.Context) ([]CDKBatch, error) {
	rows, err := l.db.QueryContext(ctx, `
SELECT id, name, reward_json, count, used_count, created_by, created_at,
       note, enabled, mail_title, gold, cera, max_uses, per_account, per_character,
       valid_from, valid_to, min_level, max_level, jobs,
       announce_mode, announce_style, announce_text,
       code_prefix, code_suffix, random_len, group_size, charset
FROM cdk_batches ORDER BY id DESC`)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var out []CDKBatch
	for rows.Next() {
		var b CDKBatch
		var raw []byte
		var enabled int
		var validFrom, validTo sql.NullTime
		if err := rows.Scan(
			&b.ID, &b.Name, &raw, &b.Count, &b.UsedCount, &b.CreatedBy, &b.CreatedAt,
			&b.Note, &enabled, &b.MailTitle, &b.Gold, &b.Cera, &b.MaxUses, &b.PerAccount, &b.PerCharacter,
			&validFrom, &validTo, &b.MinLevel, &b.MaxLevel, &b.Jobs,
			&b.AnnounceMode, &b.AnnounceStyle, &b.AnnounceText,
			&b.CodePrefix, &b.CodeSuffix, &b.RandomLen, &b.GroupSize, &b.Charset,
		); err != nil {
			return nil, err
		}
		b.Enabled = enabled != 0
		if validFrom.Valid {
			b.ValidFrom = &validFrom.Time
		}
		if validTo.Valid {
			b.ValidTo = &validTo.Time
		}
		_ = json.Unmarshal(raw, &b.Rewards)
		out = append(out, b)
	}
	return out, rows.Err()
}

// ListCDKCodesPaged returns codes for a given batch with status filter and pagination.
// status: ""=全部, "unused", "partial"(0<uses<max_uses), "used", "disabled"。
// 返回 (codes, total)。
func (l *LauncherStore) ListCDKCodesPaged(ctx context.Context, batchID int64, status string, page, size int) ([]CDKCode, int, error) {
	if page <= 0 {
		page = 1
	}
	if size <= 0 || size > 500 {
		size = 50
	}
	where := `WHERE c.batch_id=?`
	args := []any{batchID}
	switch status {
	case "unused":
		where += ` AND c.status='unused' AND c.uses=0`
	case "partial":
		where += ` AND c.status='unused' AND c.uses>0`
	case "used":
		where += ` AND c.status='used'`
	case "disabled":
		where += ` AND c.status='disabled'`
	}
	var total int
	if err := l.db.QueryRowContext(ctx, `SELECT COUNT(*) FROM cdk_codes c `+where, args...).Scan(&total); err != nil {
		return nil, 0, err
	}
	rows, err := l.db.QueryContext(ctx, `
SELECT c.id, c.batch_id, c.code, c.status, c.used_by, c.used_at, c.uses
FROM cdk_codes c `+where+` ORDER BY c.id LIMIT ? OFFSET ?`,
		append(args, size, (page-1)*size)...)
	if err != nil {
		return nil, 0, err
	}
	defer rows.Close()
	var out []CDKCode
	for rows.Next() {
		var c CDKCode
		var t sql.NullTime
		if err := rows.Scan(&c.ID, &c.BatchID, &c.Code, &c.Status, &c.UsedBy, &t, &c.Uses); err != nil {
			return nil, 0, err
		}
		if t.Valid {
			c.UsedAt = &t.Time
		}
		out = append(out, c)
	}
	return out, total, rows.Err()
}

// ListCDKCodes 兼容旧接口：返回某批次全部码（内部分页上限 10000）。
func (l *LauncherStore) ListCDKCodes(ctx context.Context, batchID int64) ([]CDKCode, error) {
	codes, _, err := l.ListCDKCodesPaged(ctx, batchID, "", 1, 10000)
	return codes, err
}

// ListCDKRedemptions returns redemption records filtered by batch/code/account, paginated.
func (l *LauncherStore) ListCDKRedemptions(ctx context.Context, batchID int64, code, accountKeyword string, page, size int) ([]CDKRedemption, int, error) {
	if page <= 0 {
		page = 1
	}
	if size <= 0 || size > 500 {
		size = 50
	}
	where := `WHERE 1=1`
	args := []any{}
	if batchID > 0 {
		where += ` AND r.batch_id=?`
		args = append(args, batchID)
	}
	if code != "" {
		where += ` AND r.code LIKE ?`
		args = append(args, "%"+code+"%")
	}
	if accountKeyword != "" {
		where += ` AND a.username LIKE ?`
		args = append(args, "%"+accountKeyword+"%")
	}
	var total int
	countSQL := `SELECT COUNT(*) FROM cdk_redemptions r JOIN accounts a ON a.id=r.account_id ` + where
	if err := l.db.QueryRowContext(ctx, countSQL, args...).Scan(&total); err != nil {
		return nil, 0, err
	}
	rows, err := l.db.QueryContext(ctx, `
SELECT r.id, r.batch_id, r.code, r.account_id, a.username, r.character_id, COALESCE(c.name,''), r.reward_json, r.redeemed_at
FROM cdk_redemptions r
JOIN accounts a ON a.id=r.account_id
LEFT JOIN characters c ON c.id=r.character_id
`+where+` ORDER BY r.id DESC LIMIT ? OFFSET ?`,
		append(args, size, (page-1)*size)...)
	if err != nil {
		return nil, 0, err
	}
	defer rows.Close()
	var out []CDKRedemption
	for rows.Next() {
		var r CDKRedemption
		var raw []byte
		if err := rows.Scan(&r.ID, &r.BatchID, &r.Code, &r.AccountID, &r.Account, &r.CharacterID, &r.Character, &raw, &r.RedeemedAt); err != nil {
			return nil, 0, err
		}
		_ = json.Unmarshal(raw, &r.Rewards)
		out = append(out, r)
	}
	return out, total, rows.Err()
}

// RedeemCDK validates and claims a code in a single transaction,
// returning the rewards to be handed to the caller.
// 校验链：存在 → 启用 → 有效期 → 等级/职业 → 单码次数 → 每账号/每角色限次。
// 发放：items 走 gm_mail；gold>0 走 characters.state.inventory.gold 直改。
// announceMode=1 时把 announceText 占位符替换后拼到第一封邮件 body 前。
// announceMode=2 (全服公告) 5051 与 wireprobe 无 IPC，暂不实现。
func (l *LauncherStore) RedeemCDK(ctx context.Context, code string, accountID, characterID int64, characterName string) ([]CDKReward, error) {
	tx, err := l.db.BeginTx(ctx, nil)
	if err != nil {
		return nil, err
	}
	defer tx.Rollback()

	// 1) 读码 + 批次
	var (
		codeID, batchID int64
		codeStatus      string
		uses            int
		raw             []byte
		b               CDKBatch
		enabled         int
		validFrom       sql.NullTime
		validTo         sql.NullTime
	)
	row := tx.QueryRowContext(ctx, `
SELECT c.id, c.status, c.uses, c.batch_id,
       b.reward_json, b.name, b.note, b.enabled, b.mail_title, b.gold, b.cera,
       b.max_uses, b.per_account, b.per_character,
       b.valid_from, b.valid_to, b.min_level, b.max_level, b.jobs,
       b.announce_mode, b.announce_style, b.announce_text
FROM cdk_codes c JOIN cdk_batches b ON b.id=c.batch_id
WHERE c.code=?`, code)
	err = row.Scan(&codeID, &codeStatus, &uses, &batchID,
		&raw, &b.Name, &b.Note, &enabled, &b.MailTitle, &b.Gold, &b.Cera,
		&b.MaxUses, &b.PerAccount, &b.PerCharacter,
		&validFrom, &validTo, &b.MinLevel, &b.MaxLevel, &b.Jobs,
		&b.AnnounceMode, &b.AnnounceStyle, &b.AnnounceText)
	if err != nil {
		if errors.Is(err, sql.ErrNoRows) {
			return nil, errors.New("CDK 不存在")
		}
		return nil, err
	}
	b.ID = batchID
	b.Enabled = enabled != 0
	if validFrom.Valid {
		b.ValidFrom = &validFrom.Time
	}
	if validTo.Valid {
		b.ValidTo = &validTo.Time
	}

	// 2) 状态/启用/有效期
	if codeStatus == "disabled" {
		return nil, errors.New("CDK 已被禁用")
	}
	if !b.Enabled {
		return nil, errors.New("批次已停用")
	}
	now := time.Now()
	if b.ValidFrom != nil && now.Before(*b.ValidFrom) {
		return nil, fmt.Errorf("CDK 尚未生效（生效时间 %s）", b.ValidFrom.Format("2006-01-02 15:04:05"))
	}
	if b.ValidTo != nil && now.After(*b.ValidTo) {
		return nil, fmt.Errorf("CDK 已过期（失效时间 %s）", b.ValidTo.Format("2006-01-02 15:04:05"))
	}

	// 3) 等级/职业
	var (
		stateRaw   []byte
		profession int
	)
	err = tx.QueryRowContext(ctx, `SELECT state, profession FROM characters WHERE id=? AND deleted_at IS NULL`, characterID).Scan(&stateRaw, &profession)
	if err != nil {
		if errors.Is(err, sql.ErrNoRows) {
			return nil, errors.New("角色不存在")
		}
		return nil, err
	}
	var st struct {
		Level byte `json:"level"`
	}
	_ = json.Unmarshal(stateRaw, &st)
	level := int(st.Level)
	if b.MinLevel > 0 && level < b.MinLevel {
		return nil, fmt.Errorf("角色等级不足（需 ≥%d）", b.MinLevel)
	}
	if b.MaxLevel > 0 && level > b.MaxLevel {
		return nil, fmt.Errorf("角色等级过高（需 ≤%d）", b.MaxLevel)
	}
	if b.Jobs != "" {
		ok := false
		for _, p := range strings.Split(b.Jobs, ",") {
			p = strings.TrimSpace(p)
			if p == "" {
				continue
			}
			if n, err := strconv.Atoi(p); err == nil && n == profession {
				ok = true
				break
			}
		}
		if !ok {
			return nil, errors.New("当前职业不在本批次允许范围内")
		}
	}

	// 4) 次数限制
	if uses >= b.MaxUses {
		return nil, errors.New("CDK 已用完")
	}
	if b.PerAccount > 0 {
		var n int
		if err := tx.QueryRowContext(ctx, `SELECT COUNT(*) FROM cdk_redemptions WHERE batch_id=? AND account_id=?`, batchID, accountID).Scan(&n); err != nil {
			return nil, err
		}
		if n >= b.PerAccount {
			return nil, fmt.Errorf("该账号在本批次已兑换 %d 次（上限 %d）", n, b.PerAccount)
		}
	}
	if b.PerCharacter > 0 {
		var n int
		if err := tx.QueryRowContext(ctx, `SELECT COUNT(*) FROM cdk_redemptions WHERE batch_id=? AND character_id=?`, batchID, characterID).Scan(&n); err != nil {
			return nil, err
		}
		if n >= b.PerCharacter {
			return nil, fmt.Errorf("该角色在本批次已兑换 %d 次（上限 %d）", n, b.PerCharacter)
		}
	}

	// 5) 乐观锁占码：uses+1，达到上限置 used
	res, err := tx.ExecContext(ctx, `
UPDATE cdk_codes
SET uses=uses+1,
    used_by=?,
    used_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)),
    status=CASE WHEN uses+1>=? THEN 'used' ELSE status END
WHERE id=? AND uses<?`,
		characterName, b.MaxUses, codeID, b.MaxUses)
	if err != nil {
		return nil, err
	}
	if n, _ := res.RowsAffected(); n == 0 {
		return nil, errors.New("CDK 并发冲突，请重试")
	}

	var rewards []CDKReward
	if err := json.Unmarshal(raw, &rewards); err != nil {
		return nil, fmt.Errorf("批次奖励格式损坏: %w", err)
	}

	// 6) 附金币：直改 state.inventory.gold（read-modify-write 同事务）
	if b.Gold > 0 {
		if err := addCharacterGoldTx(ctx, tx, characterID, stateRaw, b.Gold); err != nil {
			return nil, fmt.Errorf("发放金币失败: %w", err)
		}
	}

	// 6b) 附点券：账号级货币 account_currency.cera，同事务 upsert 后累加。
	if b.Cera > 0 {
		if err := addAccountCeraTx(ctx, tx, accountID, b.Cera); err != nil {
			return nil, fmt.Errorf("发放点券失败: %w", err)
		}
	}

	// 7) 邮件附件
	announce := renderCDKAnnounce(b.AnnounceText, map[string]string{
		"char":    characterName,
		"account": "",
		"batch":   b.Name,
		"rewards": summarizeRewards(rewards),
	})
	for i, rw := range rewards {
		if rw.Amount <= 0 {
			continue
		}
		title := rw.Title
		if title == "" {
			title = b.MailTitle
		}
		if title == "" {
			title = "CDK 兑换奖励"
		}
		body := rw.Body
		// announceMode=1 时把兑换提示拼到第一封邮件正文前
		if i == 0 && b.AnnounceMode == 1 && announce != "" {
			if body != "" {
				body = announce + "\n\n" + body
			} else {
				body = announce
			}
		}
		_, err := tx.ExecContext(ctx,
			`INSERT INTO gm_mail(to_account_id, to_character_id, template, amount, title, body)
			VALUES(?,?,?,?,?,?)`,
			accountID, characterID, rw.Template, rw.Amount, title, body)
		if err != nil {
			return nil, fmt.Errorf("发放奖励邮件失败: %w", err)
		}
	}

	// 8) 批次计数 + 兑换记录
	if _, err := tx.ExecContext(ctx, `UPDATE cdk_batches SET used_count=used_count+1 WHERE id=?`, batchID); err != nil {
		return nil, err
	}
	if _, err := tx.ExecContext(ctx,
		`INSERT INTO cdk_redemptions(code, account_id, character_id, reward_json, batch_id) VALUES(?,?,?,?,?)`,
		code, accountID, characterID, raw, batchID); err != nil {
		return nil, err
	}

	if err := tx.Commit(); err != nil {
		return nil, fmt.Errorf("兑换提交失败: %w", err)
	}
	return rewards, nil
}

// addAccountCeraTx 在既有事务里给账号加点券（account_currency.cera）。
// 与 GrantCera 同语义，但复用调用方事务，保证 CDK 兑换的原子性。
func addAccountCeraTx(ctx context.Context, tx *sql.Tx, accountID int64, delta int64) error {
	if delta <= 0 {
		return errors.New("点券数量必须为正数")
	}
	if _, err := tx.ExecContext(ctx,
		`INSERT INTO account_currency(account_id,cera) VALUES(?,0) ON CONFLICT DO NOTHING`, accountID); err != nil {
		return err
	}
	var newBal int64
	err := tx.QueryRowContext(ctx,
		`UPDATE account_currency SET cera=cera+?,updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) WHERE account_id=? RETURNING cera`,
		delta, accountID).Scan(&newBal)
	if err != nil {
		return err
	}
	if newBal < 0 {
		return errors.New("点券余额不足")
	}
	return nil
}

// addCharacterGoldTx 在既有事务里改角色 state.inventory.gold（乐观锁）。
func addCharacterGoldTx(ctx context.Context, tx *sql.Tx, characterID int64, stateRaw []byte, delta int64) error {
	var stateMap map[string]any
	if err := json.Unmarshal(stateRaw, &stateMap); err != nil {
		return err
	}
	inv, _ := stateMap["inventory"].(map[string]any)
	if inv == nil {
		inv = map[string]any{}
		stateMap["inventory"] = inv
	}
	var cur uint64
	switch v := inv["gold"].(type) {
	case float64:
		cur = uint64(v)
	case int64:
		cur = uint64(v)
	case json.Number:
		n, _ := v.Int64()
		cur = uint64(n)
	}
	if delta < 0 && uint64(-delta) > cur {
		return errors.New("金币不足")
	}
	next := cur + uint64(delta)
	if next > 0xFFFFFFFF {
		return errors.New("金币超过上限")
	}
	inv["gold"] = next
	newState, err := json.Marshal(stateMap)
	if err != nil {
		return err
	}
	res, err := tx.ExecContext(ctx, `UPDATE characters SET state=? WHERE id=? AND state=?`, newState, characterID, stateRaw)
	if err != nil {
		return err
	}
	if n, _ := res.RowsAffected(); n == 0 {
		return errors.New("角色状态已被变更，请重试")
	}
	return nil
}

// renderCDKAnnounce 替换 {char}/{account}/{batch}/{rewards} 占位符。
func renderCDKAnnounce(tpl string, vars map[string]string) string {
	if tpl == "" {
		return ""
	}
	out := tpl
	for k, v := range vars {
		out = strings.ReplaceAll(out, "{"+k+"}", v)
	}
	return out
}

// summarizeRewards 把奖励列表压缩成 "物品IDx数量, ..." 短字符串。
func summarizeRewards(rewards []CDKReward) string {
	if len(rewards) == 0 {
		return ""
	}
	var sb strings.Builder
	for i, r := range rewards {
		if i > 0 {
			sb.WriteString(", ")
		}
		sb.WriteString(strconv.FormatInt(r.Template, 10))
		sb.WriteString("x")
		sb.WriteString(strconv.FormatInt(r.Amount, 10))
	}
	return sb.String()
}

func boolToInt(b bool) int {
	if b {
		return 1
	}
	return 0
}

// ---------- Announcement ----------

// GetAnnouncement returns the single stored announcement row (empty if missing).
func (l *LauncherStore) GetAnnouncement(ctx context.Context) (content, updatedBy string, updatedAt time.Time, err error) {
	row := l.db.QueryRowContext(ctx,
		`SELECT content, updated_by, updated_at FROM launcher_announcement WHERE id=1`)
	err = row.Scan(&content, &updatedBy, &updatedAt)
	if errors.Is(err, sql.ErrNoRows) {
		return "", "", time.Time{}, nil
	}
	if err != nil {
		return "", "", time.Time{}, err
	}
	return content, updatedBy, updatedAt, nil
}

// SetAnnouncement upserts the single announcement row.
func (l *LauncherStore) SetAnnouncement(ctx context.Context, content, by string) error {
	_, err := l.db.ExecContext(ctx, `
INSERT INTO launcher_announcement(id, content, updated_by, updated_at)
VALUES(1, ?, ?, (CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)))
ON CONFLICT(id) DO UPDATE SET
 content=excluded.content,
 updated_by=excluded.updated_by,
 updated_at=excluded.updated_at`, content, by)
	return err
}

// ---------- Fame ranking ----------

// FameRankRow is one row on the fame leaderboard.
type FameRankRow struct {
	CharacterID    int64  `json:"character_id"`
	Name           string `json:"name"`
	Profession     int    `json:"profession"`
	ProfessionName string `json:"profession_name"`
	Level          int    `json:"level"`
	Fame           int64  `json:"fame"`
	Account        string `json:"account"`
}

// FameRanking returns characters ordered by max_fame descending.
func (l *LauncherStore) FameRanking(ctx context.Context, limit int, profession int) ([]FameRankRow, error) {
	if limit <= 0 {
		limit = 100
	}
	if limit > 500 {
		limit = 500
	}
	query := `
SELECT c.id, c.name, c.profession, c.max_fame, c.state, a.username
FROM characters c JOIN accounts a ON a.id=c.account_id
WHERE c.deleted_at IS NULL AND c.max_fame>0`
	args := []any{}
	if profession >= 0 {
		query += ` AND c.profession=?`
		args = append(args, profession)
	}
	query += ` ORDER BY c.max_fame DESC, c.id ASC LIMIT ?`
	args = append(args, limit)
	rows, err := l.db.QueryContext(ctx, query, args...)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var out []FameRankRow
	for rows.Next() {
		var r FameRankRow
		var state []byte
		if err := rows.Scan(&r.CharacterID, &r.Name, &r.Profession, &r.Fame, &state, &r.Account); err != nil {
			return nil, err
		}
		var s struct {
			Level byte `json:"level"`
		}
		_ = json.Unmarshal(state, &s)
		r.Level = int(s.Level)
		out = append(out, r)
	}
	return out, rows.Err()
}

// ---------- Character projection ----------

// LauncherCharacter is a minimal character row for the launcher/CDK picker.
type LauncherCharacter struct {
	ID         int64  `json:"id"`
	Name       string `json:"name"`
	Profession int    `json:"profession"`
	Level      int    `json:"level"`
}

// LauncherCharacters returns characters for an account (ordered by roster_order then id).
func (l *LauncherStore) LauncherCharacters(ctx context.Context, accountID int64) ([]LauncherCharacter, error) {
	rows, err := l.db.QueryContext(ctx,
		`SELECT id, name, profession, state FROM characters WHERE account_id=? AND deleted_at IS NULL ORDER BY COALESCE(roster_order,0), id`,
		accountID)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var out []LauncherCharacter
	for rows.Next() {
		var c LauncherCharacter
		var state []byte
		if err := rows.Scan(&c.ID, &c.Name, &c.Profession, &state); err != nil {
			return nil, err
		}
		var s struct {
			Level byte `json:"level"`
		}
		_ = json.Unmarshal(state, &s)
		c.Level = int(s.Level)
		out = append(out, c)
	}
	return out, rows.Err()
}

// ---------- GM 工具：账号操作 / 角色编辑 / 点券发放 ----------

// RenameAccount 改账号用户名。用户名 UNIQUE，重名会由 SQLite 报错返回。
// 注意：角色表 characters 通过 account_id 关联，无需联动；gm_sub_accounts
// 是独立表（GM 登录与游戏账号同名仅是约定），这里不动。
func (l *LauncherStore) RenameAccount(ctx context.Context, oldUsername, newUsername string) error {
	res, err := l.db.ExecContext(ctx,
		`UPDATE accounts SET username=? WHERE username=?`, newUsername, oldUsername)
	if err != nil {
		return err
	}
	if n, _ := res.RowsAffected(); n == 0 {
		return errors.New("账号不存在")
	}
	return nil
}

// GMCharacter 比 LauncherCharacter 多了金币/创建时间，供 GM 工具使用。
type GMCharacter struct {
	ID         int64      `json:"id"`
	AccountID  int64      `json:"account_id"`
	Name       string     `json:"name"`
	Profession int        `json:"profession"`
	Level      int        `json:"level"`
	Gold       uint64     `json:"gold"`
	CreatedAt  time.Time  `json:"created_at"`
	DeletedAt  *time.Time `json:"deleted_at,omitempty"`
}

// GMCharacters 列出账号下所有角色（含已删除），按 id 升序。
func (l *LauncherStore) GMCharacters(ctx context.Context, accountID int64) ([]GMCharacter, error) {
	rows, err := l.db.QueryContext(ctx,
		`SELECT id, account_id, name, profession, state, created_at, deleted_at FROM characters WHERE account_id=? ORDER BY id`,
		accountID)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var out []GMCharacter
	for rows.Next() {
		var c GMCharacter
		var state []byte
		var deletedAt sql.NullTime
		if err := rows.Scan(&c.ID, &c.AccountID, &c.Name, &c.Profession, &state, &c.CreatedAt, &deletedAt); err != nil {
			return nil, err
		}
		var s struct {
			Level     byte `json:"level"`
			Inventory struct {
				Gold uint64 `json:"gold"`
			} `json:"inventory"`
		}
		_ = json.Unmarshal(state, &s)
		c.Level = int(s.Level)
		c.Gold = s.Inventory.Gold
		if deletedAt.Valid {
			t := deletedAt.Time
			c.DeletedAt = &t
		}
		out = append(out, c)
	}
	return out, rows.Err()
}

// SetCharacterLevel 直接改写 state.level（乐观锁）。
// 注意：attributes 已在 state 里持久化，游戏不会按新等级重算属性；
// UI 必须提示这是"仅改数值"操作，如需满属性请用游戏内升级或重算工具。
func (l *LauncherStore) SetCharacterLevel(ctx context.Context, characterID int64, level int) error {
	if level < 1 || level > 255 {
		return errors.New("等级需在 1-255 之间")
	}
	tx, err := l.db.BeginTx(ctx, nil)
	if err != nil {
		return err
	}
	defer tx.Rollback()
	var stateRaw []byte
	if err := tx.QueryRowContext(ctx, `SELECT state FROM characters WHERE id=?`, characterID).Scan(&stateRaw); err != nil {
		if errors.Is(err, sql.ErrNoRows) {
			return errors.New("角色不存在")
		}
		return err
	}
	var stateMap map[string]any
	if err := json.Unmarshal(stateRaw, &stateMap); err != nil {
		return err
	}
	stateMap["level"] = level
	newState, err := json.Marshal(stateMap)
	if err != nil {
		return err
	}
	res, err := tx.ExecContext(ctx, `UPDATE characters SET state=? WHERE id=? AND state=?`, newState, characterID, stateRaw)
	if err != nil {
		return err
	}
	if n, _ := res.RowsAffected(); n == 0 {
		return errors.New("角色状态已被并发变更，请重试")
	}
	return tx.Commit()
}

// FindCharacterByName 按角色名精确查询（5051 爆率控制白名单用）。
// 返回角色 ID 与所属账号 ID；多个同名角色时返回 ID 最小的那个。
func (l *LauncherStore) FindCharacterByName(ctx context.Context, name string) (characterID, accountID int64, err error) {
	err = l.db.QueryRowContext(ctx,
		`SELECT id, account_id FROM characters WHERE name=? AND deleted_at IS NULL ORDER BY id LIMIT 1`,
		name).Scan(&characterID, &accountID)
	if errors.Is(err, sql.ErrNoRows) {
		return 0, 0, errors.New("角色不存在")
	}
	return characterID, accountID, err
}

// SetCharacterGold 把角色金币设置为绝对值（0 到 0xFFFFFFFF）。乐观锁。
func (l *LauncherStore) SetCharacterGold(ctx context.Context, characterID int64, gold uint64) error {
	if gold > 0xFFFFFFFF {
		return errors.New("金币超过 32 位上限")
	}
	tx, err := l.db.BeginTx(ctx, nil)
	if err != nil {
		return err
	}
	defer tx.Rollback()
	var stateRaw []byte
	if err := tx.QueryRowContext(ctx, `SELECT state FROM characters WHERE id=?`, characterID).Scan(&stateRaw); err != nil {
		if errors.Is(err, sql.ErrNoRows) {
			return errors.New("角色不存在")
		}
		return err
	}
	var stateMap map[string]any
	if err := json.Unmarshal(stateRaw, &stateMap); err != nil {
		return err
	}
	inv, _ := stateMap["inventory"].(map[string]any)
	if inv == nil {
		inv = map[string]any{}
		stateMap["inventory"] = inv
	}
	inv["gold"] = gold
	newState, err := json.Marshal(stateMap)
	if err != nil {
		return err
	}
	res, err := tx.ExecContext(ctx, `UPDATE characters SET state=? WHERE id=? AND state=?`, newState, characterID, stateRaw)
	if err != nil {
		return err
	}
	if n, _ := res.RowsAffected(); n == 0 {
		return errors.New("角色状态已被并发变更，请重试")
	}
	return tx.Commit()
}

// GrantCera 给账号加/减点券（delta 可为负），返回新余额。
// 余额不能为负；首次发放会插入一行 0 余额再调整。
func (l *LauncherStore) GrantCera(ctx context.Context, accountID int64, delta int64) (uint64, error) {
	if delta == 0 {
		return 0, errors.New("点券数量不能为 0")
	}
	tx, err := l.db.BeginTx(ctx, nil)
	if err != nil {
		return 0, err
	}
	defer tx.Rollback()
	if _, err := tx.ExecContext(ctx,
		`INSERT INTO account_currency(account_id,cera) VALUES(?,0) ON CONFLICT DO NOTHING`, accountID); err != nil {
		return 0, err
	}
	var newBal int64
	err = tx.QueryRowContext(ctx,
		`UPDATE account_currency SET cera=cera+?,updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) WHERE account_id=? RETURNING cera`,
		delta, accountID).Scan(&newBal)
	if err != nil {
		return 0, err
	}
	if newBal < 0 {
		return 0, errors.New("点券余额不足")
	}
	if err := tx.Commit(); err != nil {
		return 0, err
	}
	return uint64(newBal), nil
}

// AccountCeraBalance 查询账号当前点券余额。
func (l *LauncherStore) AccountCeraBalance(ctx context.Context, accountID int64) (uint64, error) {
	var cera int64
	err := l.db.QueryRowContext(ctx,
		`SELECT CAST(COALESCE((SELECT cera FROM account_currency WHERE account_id=?),0) AS INTEGER)`, accountID).Scan(&cera)
	if err != nil || cera < 0 {
		return 0, err
	}
	return uint64(cera), nil
}

// ---------- Bug Reports ----------

type BugReport struct {
	ID            int64      `json:"id"`
	Username      string     `json:"username"`
	AccountID     int64      `json:"account_id"`
	CharacterName string     `json:"character_name"`
	Title         string     `json:"title"`
	Category      string     `json:"category"`
	Severity      string     `json:"severity"`
	Body          string     `json:"body"`
	Screenshot    string     `json:"screenshot"`
	Status        string     `json:"status"`
	Resolution    string     `json:"resolution"`
	ResolvedBy    string     `json:"resolved_by"`
	ResolvedAt    *time.Time `json:"resolved_at,omitempty"`
	CreatedAt     time.Time  `json:"created_at"`
}

func (l *LauncherStore) CreateBugReport(ctx context.Context, username string, accountID int64, characterName, title, category, severity, body, screenshot string) (int64, error) {
	res, err := l.db.ExecContext(ctx, `INSERT INTO bug_reports(username, account_id, character_name, title, category, severity, body, screenshot) VALUES(?,?,?,?,?,?,?,?)`,
		username, accountID, characterName, title, category, severity, body, screenshot)
	if err != nil {
		return 0, err
	}
	return res.LastInsertId()
}

func (l *LauncherStore) ListBugReports(ctx context.Context, status, category, severity, keyword string, page, size int) ([]BugReport, int, error) {
	if page <= 0 {
		page = 1
	}
	if size <= 0 || size > 500 {
		size = 30
	}
	where := `WHERE 1=1`
	args := []any{}
	if status != "" {
		where += ` AND status=?`
		args = append(args, status)
	}
	if category != "" {
		where += ` AND category=?`
		args = append(args, category)
	}
	if severity != "" {
		where += ` AND severity=?`
		args = append(args, severity)
	}
	if keyword != "" {
		where += ` AND (title LIKE ? OR body LIKE ? OR username LIKE ?)`
		kw := "%" + keyword + "%"
		args = append(args, kw, kw, kw)
	}
	var total int
	if err := l.db.QueryRowContext(ctx, `SELECT COUNT(*) FROM bug_reports `+where, args...).Scan(&total); err != nil {
		return nil, 0, err
	}
	rows, err := l.db.QueryContext(ctx, `
SELECT id, username, account_id, character_name, title, category, severity, body, screenshot, status, resolution, resolved_by, resolved_at, created_at
FROM bug_reports `+where+` ORDER BY id DESC LIMIT ? OFFSET ?`,
		append(args, size, (page-1)*size)...)
	if err != nil {
		return nil, 0, err
	}
	defer rows.Close()
	var out []BugReport
	for rows.Next() {
		var r BugReport
		var resolvedAt sql.NullTime
		if err := rows.Scan(&r.ID, &r.Username, &r.AccountID, &r.CharacterName, &r.Title, &r.Category, &r.Severity,
			&r.Body, &r.Screenshot, &r.Status, &r.Resolution, &r.ResolvedBy, &resolvedAt, &r.CreatedAt); err != nil {
			return nil, 0, err
		}
		if resolvedAt.Valid {
			t := resolvedAt.Time
			r.ResolvedAt = &t
		}
		out = append(out, r)
	}
	return out, total, rows.Err()
}

// ListBugReportsByAccount 按账号倒序列出该账号自己的反馈（玩家端「我的反馈」，
// 上限 limit 防止拖全表；账号隔离由调用方保证 accountID 来自服务端验证而非客户端自报）。
func (l *LauncherStore) ListBugReportsByAccount(ctx context.Context, accountID int64, limit int) ([]BugReport, error) {
	if limit <= 0 || limit > 200 {
		limit = 50
	}
	rows, err := l.db.QueryContext(ctx, `
SELECT id, username, account_id, character_name, title, category, severity, body, screenshot, status, resolution, resolved_by, resolved_at, created_at
FROM bug_reports WHERE account_id=? ORDER BY id DESC LIMIT ?`, accountID, limit)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var out []BugReport
	for rows.Next() {
		var r BugReport
		var resolvedAt sql.NullTime
		if err := rows.Scan(&r.ID, &r.Username, &r.AccountID, &r.CharacterName, &r.Title, &r.Category, &r.Severity,
			&r.Body, &r.Screenshot, &r.Status, &r.Resolution, &r.ResolvedBy, &resolvedAt, &r.CreatedAt); err != nil {
			return nil, err
		}
		if resolvedAt.Valid {
			t := resolvedAt.Time
			r.ResolvedAt = &t
		}
		out = append(out, r)
	}
	return out, rows.Err()
}

type BugReportStats struct {
	Total      int `json:"total"`
	Open       int `json:"open"`
	Resolved   int `json:"resolved"`
	Closed     int `json:"closed"`
	Bug        int `json:"bug"`
	Suggestion int `json:"suggestion"`
	Question   int `json:"question"`
	Feature    int `json:"feature"`
}

func (l *LauncherStore) GetBugReportStats(ctx context.Context) (*BugReportStats, error) {
	stats := &BugReportStats{}
	err := l.db.QueryRowContext(ctx, `
SELECT COUNT(*),
 SUM(CASE WHEN status='open' THEN 1 ELSE 0 END),
 SUM(CASE WHEN status='resolved' THEN 1 ELSE 0 END),
 SUM(CASE WHEN status='closed' THEN 1 ELSE 0 END),
 SUM(CASE WHEN category='bug' THEN 1 ELSE 0 END),
 SUM(CASE WHEN category='suggestion' THEN 1 ELSE 0 END),
 SUM(CASE WHEN category='question' THEN 1 ELSE 0 END),
 SUM(CASE WHEN category='feature' THEN 1 ELSE 0 END)
FROM bug_reports`).Scan(&stats.Total, &stats.Open, &stats.Resolved, &stats.Closed,
		&stats.Bug, &stats.Suggestion, &stats.Question, &stats.Feature)
	if err != nil {
		return nil, err
	}
	return stats, nil
}

func (l *LauncherStore) GetBugReport(ctx context.Context, id int64) (*BugReport, error) {
	row := l.db.QueryRowContext(ctx, `
SELECT id, username, account_id, character_name, title, category, severity, body, screenshot, status, resolution, resolved_by, resolved_at, created_at
FROM bug_reports WHERE id=?`, id)
	var r BugReport
	var resolvedAt sql.NullTime
	err := row.Scan(&r.ID, &r.Username, &r.AccountID, &r.CharacterName, &r.Title, &r.Category, &r.Severity,
		&r.Body, &r.Screenshot, &r.Status, &r.Resolution, &r.ResolvedBy, &resolvedAt, &r.CreatedAt)
	if errors.Is(err, sql.ErrNoRows) {
		return nil, errors.New("Bug 反馈不存在")
	}
	if err != nil {
		return nil, err
	}
	if resolvedAt.Valid {
		t := resolvedAt.Time
		r.ResolvedAt = &t
	}
	return &r, nil
}

func (l *LauncherStore) ResolveBugReport(ctx context.Context, id int64, resolution, resolvedBy, status string) error {
	var q string
	var args []any
	if status == "resolved" {
		q = `UPDATE bug_reports SET resolution=?, resolved_by=?, status=?, resolved_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) WHERE id=?`
		args = []any{resolution, resolvedBy, status, id}
	} else {
		q = `UPDATE bug_reports SET resolution=?, resolved_by=?, status=? WHERE id=?`
		args = []any{resolution, resolvedBy, status, id}
	}
	res, err := l.db.ExecContext(ctx, q, args...)
	if err != nil {
		return err
	}
	if n, _ := res.RowsAffected(); n == 0 {
		return errors.New("Bug 反馈不存在")
	}
	return nil
}

func (l *LauncherStore) DeleteBugReport(ctx context.Context, id int64) error {
	res, err := l.db.ExecContext(ctx, `DELETE FROM bug_reports WHERE id=?`, id)
	if err != nil {
		return err
	}
	if n, _ := res.RowsAffected(); n == 0 {
		return errors.New("Bug 反馈不存在")
	}
	return nil
}
