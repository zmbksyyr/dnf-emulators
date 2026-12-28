package database

import (
	"context"
	"crypto/rand"
	"crypto/sha256"
	"database/sql"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"strings"
	"time"
)

// WardrobePolicy is an operator exclusion policy, not a second item catalog.
// Item membership, clone type and profession always come from the current PVF.
type WardrobePolicy struct {
	IDs      []uint32 `json:"ids"`
	Parts    []string `json:"parts"`
	Sets     []string `json:"sets"`
	Keywords []string `json:"keywords"`
}
type WardrobeConfig struct {
	Revision     int64          `json:"revision"`
	Price        int64          `json:"price"`
	Policy       WardrobePolicy `json:"policy"`
	TotalRewards []int64        `json:"total_rewards"`
	JobRewards   []int64        `json:"job_rewards"`
}
type WardrobeItem struct {
	ID   uint32   `json:"id"`
	Name string   `json:"name"`
	Part string   `json:"part"`
	Sets []string `json:"sets"`
}
type WardrobeLook struct {
	Source     string         `json:"source"`
	Profession int            `json:"profession"`
	GrowType   int            `json:"grow_type"`
	Items      []WardrobeItem `json:"items"`
}

func (p WardrobePolicy) Allows(look WardrobeLook) bool {
	for _, it := range look.Items {
		for _, id := range p.IDs {
			if id == it.ID {
				return false
			}
		}
		for _, part := range p.Parts {
			if part == it.Part {
				return false
			}
		}
		for _, word := range p.Keywords {
			if word != "" && strings.Contains(strings.ToLower(it.Name), strings.ToLower(word)) {
				return false
			}
		}
		for _, set := range p.Sets {
			for _, member := range it.Sets {
				if set == member {
					return false
				}
			}
		}
	}
	return true
}
func (c WardrobeConfig) Validate() error {
	if c.Price < 0 || c.Price > 1000000000 {
		return fmt.Errorf("整套价格须为 0～1000000000 点券")
	}
	if len(c.TotalRewards) > 100 || len(c.JobRewards) > 100 {
		return fmt.Errorf("榜单最多配置前 100 名")
	}
	for _, list := range [][]int64{c.TotalRewards, c.JobRewards} {
		for _, n := range list {
			if n < 0 || n > 1000000000 {
				return fmt.Errorf("奖励金额超出范围")
			}
		}
	}
	if len(c.Policy.IDs) > 10000 || len(c.Policy.Parts) > 11 || len(c.Policy.Sets) > 2000 || len(c.Policy.Keywords) > 200 {
		return fmt.Errorf("黑名单条目过多")
	}
	parts := "|hair|hat|face|breast|coat|waist|pants|shoes|skin|weapon|aurora|"
	for _, part := range c.Policy.Parts {
		if part == "" || !strings.Contains(parts, "|"+part+"|") {
			return fmt.Errorf("未知部位 %q", part)
		}
	}
	for _, list := range [][]string{c.Policy.Sets, c.Policy.Keywords} {
		for _, word := range list {
			if strings.TrimSpace(word) == "" || len([]rune(word)) > 120 {
				return fmt.Errorf("黑名单不能包含空白项或过长文本")
			}
		}
	}
	return nil
}

func (l *LauncherStore) MigrateWardrobe(ctx context.Context) error {
	_, err := l.db.ExecContext(ctx, `
CREATE TABLE IF NOT EXISTS wardrobe_sessions(token_hash TEXT PRIMARY KEY,account_id INTEGER NOT NULL REFERENCES accounts(id),expires INTEGER NOT NULL);
CREATE INDEX IF NOT EXISTS wardrobe_sessions_account ON wardrobe_sessions(account_id,expires);
CREATE TABLE IF NOT EXISTS wardrobe_config(revision INTEGER PRIMARY KEY AUTOINCREMENT,effective INTEGER NOT NULL,data TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS wardrobe_clock(id INTEGER PRIMARY KEY CHECK(id=1),next_cutoff INTEGER NOT NULL);
CREATE TABLE IF NOT EXISTS wardrobe_shares(id INTEGER PRIMARY KEY AUTOINCREMENT,account_id INTEGER NOT NULL REFERENCES accounts(id),title TEXT NOT NULL,profession INTEGER NOT NULL,look TEXT NOT NULL,created INTEGER NOT NULL,deleted INTEGER);
CREATE INDEX IF NOT EXISTS wardrobe_shares_owner ON wardrobe_shares(account_id,deleted);
CREATE TABLE IF NOT EXISTS wardrobe_favorites(id INTEGER PRIMARY KEY AUTOINCREMENT,account_id INTEGER NOT NULL REFERENCES accounts(id),share_id INTEGER NOT NULL REFERENCES wardrobe_shares(id),title TEXT NOT NULL,look TEXT NOT NULL,created INTEGER NOT NULL,removed INTEGER);
CREATE UNIQUE INDEX IF NOT EXISTS wardrobe_favorites_active ON wardrobe_favorites(account_id,share_id) WHERE removed IS NULL;
CREATE INDEX IF NOT EXISTS wardrobe_favorites_votes ON wardrobe_favorites(share_id,created,removed);
CREATE TABLE IF NOT EXISTS wardrobe_orders(id TEXT PRIMARY KEY,account_id INTEGER NOT NULL REFERENCES accounts(id),request TEXT NOT NULL,payload TEXT NOT NULL,receipt TEXT,created INTEGER NOT NULL);
CREATE INDEX IF NOT EXISTS wardrobe_orders_owner ON wardrobe_orders(account_id,created);
CREATE TABLE IF NOT EXISTS wardrobe_rankings(cutoff INTEGER NOT NULL,board TEXT NOT NULL,rank INTEGER NOT NULL,account_id INTEGER NOT NULL,share_id INTEGER NOT NULL,title TEXT NOT NULL,votes INTEGER NOT NULL,reward INTEGER NOT NULL,paid INTEGER NOT NULL DEFAULT 0,error TEXT NOT NULL DEFAULT '',attempted INTEGER NOT NULL DEFAULT 0,PRIMARY KEY(cutoff,board,rank),UNIQUE(cutoff,board,account_id));
`)
	if err != nil {
		return err
	}
	if err = l.ensureColumn(ctx, "wardrobe_rankings", "attempted", "attempted INTEGER NOT NULL DEFAULT 0"); err != nil {
		return err
	}
	now := time.Now()
	tx, err := l.db.BeginTx(ctx, nil)
	if err != nil {
		return err
	}
	defer tx.Rollback()
	data, _ := json.Marshal(WardrobeConfig{Price: 1000, TotalRewards: []int64{}, JobRewards: []int64{}})
	if _, err = tx.ExecContext(ctx, `INSERT INTO wardrobe_config(effective,data) SELECT ?,? WHERE NOT EXISTS(SELECT 1 FROM wardrobe_config)`, now.UnixMilli(), string(data)); err != nil {
		return err
	}
	if _, err = tx.ExecContext(ctx, `INSERT INTO wardrobe_clock(id,next_cutoff) VALUES(1,?) ON CONFLICT(id) DO NOTHING`, NextWardrobeCutoff(now).Unix()); err != nil {
		return err
	}
	return tx.Commit()
}
func NextWardrobeCutoff(now time.Time) time.Time {
	z := time.FixedZone("Asia/Shanghai", 8*3600)
	t := now.In(z)
	c := time.Date(t.Year(), t.Month(), t.Day(), 6, 0, 0, 0, z)
	if !c.After(t) {
		c = c.AddDate(0, 0, 1)
	}
	return c
}
func (l *LauncherStore) NewWardrobeSession(ctx context.Context, account int64) (string, error) {
	b := make([]byte, 32)
	if _, err := rand.Read(b); err != nil {
		return "", err
	}
	token := hex.EncodeToString(b)
	h := sha256.Sum256([]byte(token))
	now := time.Now().Unix()
	tx, err := l.db.BeginTx(ctx, nil)
	if err != nil {
		return "", err
	}
	defer tx.Rollback()
	if _, err = tx.ExecContext(ctx, `DELETE FROM wardrobe_sessions WHERE expires<=? OR token_hash IN (SELECT token_hash FROM wardrobe_sessions WHERE account_id=? ORDER BY expires DESC LIMIT -1 OFFSET 4)`, now, account); err != nil {
		return "", err
	}
	if _, err = tx.ExecContext(ctx, `INSERT INTO wardrobe_sessions VALUES(?,?,?)`, hex.EncodeToString(h[:]), account, now+12*3600); err != nil {
		return "", err
	}
	return token, tx.Commit()
}
func (l *LauncherStore) WardrobeSession(ctx context.Context, token string) (int64, error) {
	if len(token) != 64 {
		return 0, fmt.Errorf("请重新登录账号")
	}
	h := sha256.Sum256([]byte(token))
	var account int64
	err := l.db.QueryRowContext(ctx, `SELECT account_id FROM wardrobe_sessions WHERE token_hash=? AND expires>?`, hex.EncodeToString(h[:]), time.Now().Unix()).Scan(&account)
	return account, err
}
func (l *LauncherStore) RevokeWardrobeSession(ctx context.Context, token string) error {
	h := sha256.Sum256([]byte(token))
	_, err := l.db.ExecContext(ctx, `DELETE FROM wardrobe_sessions WHERE token_hash=?`, hex.EncodeToString(h[:]))
	return err
}
func (l *LauncherStore) WardrobeConfig(ctx context.Context) (WardrobeConfig, error) {
	var c WardrobeConfig
	var raw string
	var rev int64
	err := l.db.QueryRowContext(ctx, `SELECT revision,data FROM wardrobe_config ORDER BY revision DESC LIMIT 1`).Scan(&rev, &raw)
	if err == nil {
		err = json.Unmarshal([]byte(raw), &c)
	}
	c.Revision = rev
	return c, err
}
func (l *LauncherStore) SaveWardrobeConfig(ctx context.Context, c WardrobeConfig) (WardrobeConfig, error) {
	if err := c.Validate(); err != nil {
		return c, err
	}
	tx, err := l.db.BeginTx(ctx, nil)
	if err != nil {
		return c, err
	}
	defer tx.Rollback()
	var rev int64
	if err = tx.QueryRowContext(ctx, `SELECT MAX(revision) FROM wardrobe_config`).Scan(&rev); err != nil {
		return c, err
	}
	if rev != c.Revision {
		return c, fmt.Errorf("设置已被其他管理员修改，请刷新后重试")
	}
	raw, _ := json.Marshal(c)
	res, err := tx.ExecContext(ctx, `INSERT INTO wardrobe_config(effective,data) VALUES(?,?)`, time.Now().UnixMilli(), string(raw))
	if err != nil {
		return c, err
	}
	c.Revision, err = res.LastInsertId()
	if err != nil {
		return c, err
	}
	return c, tx.Commit()
}

type WardrobeShare struct {
	ID       int64        `json:"id"`
	Title    string       `json:"title"`
	Look     WardrobeLook `json:"look"`
	Votes    int          `json:"votes"`
	Mine     bool         `json:"mine"`
	Favorite bool         `json:"favorite"`
	Deleted  bool         `json:"deleted"`
	Blocked  bool         `json:"blocked"`
}

func (l *LauncherStore) PublishWardrobe(ctx context.Context, account int64, title string, look WardrobeLook, revision int64) (int64, error) {
	title = strings.TrimSpace(title)
	if len([]rune(title)) < 1 || len([]rune(title)) > 40 {
		return 0, fmt.Errorf("分享名称需为 1～40 字")
	}
	tx, err := l.db.BeginTx(ctx, nil)
	if err != nil {
		return 0, err
	}
	defer tx.Rollback()
	var rev int64
	var count int
	if err = tx.QueryRowContext(ctx, `SELECT MAX(revision) FROM wardrobe_config`).Scan(&rev); err != nil {
		return 0, err
	}
	if rev != revision {
		return 0, fmt.Errorf("规则已更新，请刷新后重新发布")
	}
	if err = tx.QueryRowContext(ctx, `SELECT COUNT(*) FROM wardrobe_shares WHERE account_id=? AND deleted IS NULL`, account).Scan(&count); err != nil {
		return 0, err
	}
	if count >= 10 {
		return 0, fmt.Errorf("分享名额已满（10/10），请先删除旧分享")
	}
	raw, _ := json.Marshal(look)
	res, err := tx.ExecContext(ctx, `INSERT INTO wardrobe_shares(account_id,title,profession,look,created) VALUES(?,?,?,?,?)`, account, title, look.Profession, string(raw), time.Now().UnixMilli())
	if err != nil {
		return 0, err
	}
	id, err := res.LastInsertId()
	if err != nil {
		return 0, err
	}
	return id, tx.Commit()
}
func (l *LauncherStore) DeleteWardrobeShare(ctx context.Context, account, id int64, admin bool) error {
	res, err := l.db.ExecContext(ctx, `UPDATE wardrobe_shares SET deleted=? WHERE id=? AND deleted IS NULL AND (account_id=? OR ?=1)`, time.Now().UnixMilli(), id, account, admin)
	if err != nil {
		return err
	}
	n, err := res.RowsAffected()
	if err == nil && n == 0 {
		return fmt.Errorf("分享不存在或无权删除")
	}
	return err
}
func (l *LauncherStore) FavoriteWardrobe(ctx context.Context, account, id int64, add bool) error {
	tx, err := l.db.BeginTx(ctx, nil)
	if err != nil {
		return err
	}
	defer tx.Rollback()
	now := time.Now().UnixMilli()
	if !add {
		_, err = tx.ExecContext(ctx, `UPDATE wardrobe_favorites SET removed=? WHERE account_id=? AND share_id=? AND removed IS NULL`, now, account, id)
		if err != nil {
			return err
		}
		return tx.Commit()
	}
	var owner int64
	var title, raw string
	if err = tx.QueryRowContext(ctx, `SELECT account_id,title,look FROM wardrobe_shares WHERE id=? AND deleted IS NULL`, id).Scan(&owner, &title, &raw); err != nil {
		return fmt.Errorf("分享不存在或已删除")
	}
	if owner == account {
		return fmt.Errorf("不能收藏自己的分享")
	}
	var count, exists int
	if err = tx.QueryRowContext(ctx, `SELECT COUNT(*),COALESCE(MAX(share_id=?),0) FROM wardrobe_favorites WHERE account_id=? AND removed IS NULL`, id, account).Scan(&count, &exists); err != nil {
		return err
	}
	if exists != 0 {
		return nil
	}
	if count >= 10 {
		return fmt.Errorf("收藏位已满（10/10），请先取消旧收藏")
	}
	var policyRaw string
	if err = tx.QueryRowContext(ctx, `SELECT data FROM wardrobe_config ORDER BY revision DESC LIMIT 1`).Scan(&policyRaw); err != nil {
		return err
	}
	var c WardrobeConfig
	var look WardrobeLook
	if err = json.Unmarshal([]byte(policyRaw), &c); err != nil {
		return err
	}
	if err = json.Unmarshal([]byte(raw), &look); err != nil {
		return err
	}
	if !c.Policy.Allows(look) {
		return fmt.Errorf("该搭配已被运营规则屏蔽")
	}
	_, err = tx.ExecContext(ctx, `INSERT INTO wardrobe_favorites(account_id,share_id,title,look,created) VALUES(?,?,?,?,?)`, account, id, title, raw, now)
	if err != nil {
		return err
	}
	return tx.Commit()
}
func (l *LauncherStore) ListWardrobe(ctx context.Context, account int64, mode string, profession, offset int) ([]WardrobeShare, error) {
	if offset < 0 || offset > 100000 {
		return nil, fmt.Errorf("页码无效")
	}
	c, err := l.WardrobeConfig(ctx)
	if err != nil {
		return nil, err
	}
	var rows *sql.Rows
	if mode == "favorites" {
		rows, err = l.db.QueryContext(ctx, `SELECT s.id,s.account_id,f.title,f.look,s.deleted IS NOT NULL, (SELECT COUNT(*) FROM wardrobe_favorites v WHERE v.share_id=s.id AND v.removed IS NULL),1 FROM wardrobe_favorites f JOIN wardrobe_shares s ON s.id=f.share_id WHERE f.account_id=? AND f.removed IS NULL ORDER BY f.id DESC`, account)
	} else {
		rows, err = l.db.QueryContext(ctx, `SELECT s.id,s.account_id,s.title,s.look,s.deleted IS NOT NULL,(SELECT COUNT(*) FROM wardrobe_favorites f WHERE f.share_id=s.id AND f.removed IS NULL) AS votes,EXISTS(SELECT 1 FROM wardrobe_favorites f WHERE f.share_id=s.id AND f.account_id=? AND f.removed IS NULL) FROM wardrobe_shares s WHERE (?='admin' OR s.deleted IS NULL) AND (?!='mine' OR s.account_id=?) AND (?<0 OR s.profession=?) ORDER BY votes DESC,s.created,s.id`, account, mode, mode, account, profession, profession)
	}
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	out := []WardrobeShare{}
	matched := 0
	for rows.Next() {
		var v WardrobeShare
		var owner int64
		var raw string
		if err = rows.Scan(&v.ID, &owner, &v.Title, &raw, &v.Deleted, &v.Votes, &v.Favorite); err != nil {
			return nil, err
		}
		if err = json.Unmarshal([]byte(raw), &v.Look); err != nil {
			return nil, err
		}
		v.Mine = owner == account
		v.Blocked = !c.Policy.Allows(v.Look)
		if mode == "showcase" && v.Blocked {
			continue
		}
		if matched >= offset && len(out) < 24 {
			out = append(out, v)
		}
		matched++
		if len(out) == 24 {
			break
		}
	}
	return out, rows.Err()
}

type WardrobeOrder struct {
	ID      string          `json:"id"`
	Payload json.RawMessage `json:"-"`
	Receipt json.RawMessage `json:"receipt,omitempty"`
	Created int64           `json:"created"`
}

func (l *LauncherStore) WardrobeOrder(ctx context.Context, account int64, id string) (WardrobeOrder, error) {
	var o WardrobeOrder
	var p string
	var receipt sql.NullString
	err := l.db.QueryRowContext(ctx, `SELECT id,payload,receipt,created FROM wardrobe_orders WHERE account_id=? AND id=?`, account, id).Scan(&o.ID, &p, &receipt, &o.Created)
	o.Payload = json.RawMessage(p)
	if receipt.Valid {
		o.Receipt = json.RawMessage(receipt.String)
	}
	return o, err
}
func (l *LauncherStore) ReserveWardrobeOrder(ctx context.Context, account int64, id, request string, payload []byte, revision int64) (WardrobeOrder, error) {
	tx, err := l.db.BeginTx(ctx, nil)
	if err != nil {
		return WardrobeOrder{}, err
	}
	defer tx.Rollback()
	var old string
	err = tx.QueryRowContext(ctx, `SELECT request FROM wardrobe_orders WHERE id=? AND account_id=?`, id, account).Scan(&old)
	if err == nil {
		if old != request {
			return WardrobeOrder{}, fmt.Errorf("订单号已用于另一套搭配，请勿更改重试内容")
		}
		if err = tx.Commit(); err != nil {
			return WardrobeOrder{}, err
		}
		return l.WardrobeOrder(ctx, account, id)
	}
	if !errors.Is(err, sql.ErrNoRows) {
		return WardrobeOrder{}, err
	}
	var rev int64
	if err = tx.QueryRowContext(ctx, `SELECT MAX(revision) FROM wardrobe_config`).Scan(&rev); err != nil {
		return WardrobeOrder{}, err
	}
	if rev != revision {
		return WardrobeOrder{}, fmt.Errorf("价格或规则已更新，请重新确认")
	}
	_, err = tx.ExecContext(ctx, `INSERT INTO wardrobe_orders(id,account_id,request,payload,created) VALUES(?,?,?,?,?)`, id, account, request, string(payload), time.Now().Unix())
	if err != nil {
		return WardrobeOrder{}, err
	}
	if err = tx.Commit(); err != nil {
		return WardrobeOrder{}, err
	}
	return l.WardrobeOrder(ctx, account, id)
}
func (l *LauncherStore) CompleteWardrobeOrder(ctx context.Context, account int64, id string, receipt []byte) error {
	if !json.Valid(receipt) {
		return fmt.Errorf("购买回执无效")
	}
	_, err := l.db.ExecContext(ctx, `UPDATE wardrobe_orders SET receipt=? WHERE id=? AND account_id=? AND receipt IS NULL`, string(receipt), id, account)
	return err
}
func (l *LauncherStore) ListWardrobeOrders(ctx context.Context, account int64) ([]WardrobeOrder, error) {
	rows, err := l.db.QueryContext(ctx, `SELECT id,receipt,created FROM wardrobe_orders WHERE account_id=? ORDER BY created DESC LIMIT 30`, account)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	out := []WardrobeOrder{}
	for rows.Next() {
		var o WardrobeOrder
		var r sql.NullString
		if err = rows.Scan(&o.ID, &r, &o.Created); err != nil {
			return nil, err
		}
		if r.Valid {
			o.Receipt = json.RawMessage(r.String)
		}
		out = append(out, o)
	}
	return out, rows.Err()
}
