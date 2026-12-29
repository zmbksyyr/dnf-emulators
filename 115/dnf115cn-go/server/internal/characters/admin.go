package characters

import (
	"context"
	"database/sql"
	"encoding/json"
	"fmt"
	"strings"
	"time"
)

type AdminRole struct {
	ID                        int64
	Name, Account, WalletMode string
	Level                     byte
	Gold, Cera                uint32
}
type AdminOperation struct{ Key, Kind, Payload, Result, Created string }

func (s *Store) OpenAdmin(ctx context.Context) error {
	_, e := s.db.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS admin_operations_v114(request_key TEXT PRIMARY KEY,kind TEXT NOT NULL,payload TEXT NOT NULL,result TEXT NOT NULL,created TEXT NOT NULL)`)
	return e
}
func (s *Store) AdminRoles(ctx context.Context) ([]AdminRole, error) {
	rows, e := s.db.QueryContext(ctx, `SELECT c.id,c.name,c.account,c.level,coalesce(w.gold,0),coalesce(a.balance,w.cera,0),CASE WHEN a.account IS NULL THEN '角色旧钱包' ELSE '账号共享钱包' END FROM characters c LEFT JOIN wallets w ON w.character_id=c.id LEFT JOIN account_cera_v109 a ON a.account=c.account WHERE c.account NOT LIKE 'deleted:%' ORDER BY c.id`)
	if e != nil {
		return nil, e
	}
	defer rows.Close()
	out := []AdminRole{}
	for rows.Next() {
		var r AdminRole
		if e = rows.Scan(&r.ID, &r.Name, &r.Account, &r.Level, &r.Gold, &r.Cera, &r.WalletMode); e != nil {
			return nil, e
		}
		out = append(out, r)
	}
	return out, rows.Err()
}
func (s *Store) AdminHistory(ctx context.Context) ([]AdminOperation, error) {
	rows, e := s.db.QueryContext(ctx, `SELECT request_key,kind,payload,result,created FROM admin_operations_v114 ORDER BY rowid DESC LIMIT 50`)
	if e != nil {
		return nil, e
	}
	defer rows.Close()
	out := []AdminOperation{}
	for rows.Next() {
		var r AdminOperation
		if e = rows.Scan(&r.Key, &r.Kind, &r.Payload, &r.Result, &r.Created); e != nil {
			return nil, e
		}
		out = append(out, r)
	}
	return out, rows.Err()
}
func adminReplay(ctx context.Context, tx *sql.Tx, key, kind, payload string) (string, bool, error) {
	if len(key) < 16 || len(key) > 128 {
		return "", false, fmt.Errorf("无效操作流水号")
	}
	var oldKind, oldPayload, result string
	e := tx.QueryRowContext(ctx, `SELECT kind,payload,result FROM admin_operations_v114 WHERE request_key=?`, key).Scan(&oldKind, &oldPayload, &result)
	if e == sql.ErrNoRows {
		return "", false, nil
	}
	if e != nil {
		return "", false, e
	}
	if oldKind != kind || oldPayload != payload {
		return "", false, fmt.Errorf("相同流水号对应不同操作")
	}
	return result, true, nil
}
func adminRecord(ctx context.Context, tx *sql.Tx, key, kind, payload, result string) error {
	_, e := tx.ExecContext(ctx, `INSERT INTO admin_operations_v114 VALUES(?,?,?,?,?)`, key, kind, payload, result, time.Now().UTC().Format(time.RFC3339Nano))
	return e
}
func (s *Store) AdminRecharge(ctx context.Context, key string, role int64, currency string, amount uint32) (string, error) {
	if amount == 0 || amount > 2147483647 || (currency != "gold" && currency != "cera") {
		return "", fmt.Errorf("无效币种或充值数量")
	}
	raw, _ := json.Marshal(struct {
		Role     int64
		Currency string
		Amount   uint32
	}{role, currency, amount})
	payload := string(raw)
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return "", e
	}
	defer tx.Rollback()
	if r, ok, e := adminReplay(ctx, tx, key, "recharge", payload); e != nil || ok {
		return r, e
	}
	account, e := accountForCera(ctx, tx, role)
	if e != nil {
		return "", e
	}
	var before uint32
	mode := "角色旧钱包"
	var update string
	var owner any = role
	if currency == "gold" {
		e = tx.QueryRowContext(ctx, `SELECT gold FROM wallets WHERE character_id=?`, role).Scan(&before)
		update = `UPDATE wallets SET gold=? WHERE character_id=?`
	} else {
		e = tx.QueryRowContext(ctx, `SELECT balance FROM account_cera_v109 WHERE account=?`, account).Scan(&before)
		if e == nil {
			mode = "账号共享钱包"
			owner = account
			update = `UPDATE account_cera_v109 SET balance=? WHERE account=?`
		} else if e == sql.ErrNoRows {
			e = tx.QueryRowContext(ctx, `SELECT cera FROM wallets WHERE character_id=? AND cera_seeded=1`, role).Scan(&before)
			update = `UPDATE wallets SET cera=? WHERE character_id=?`
		}
	}
	if e != nil {
		return "", e
	}
	after := uint64(before) + uint64(amount)
	if after > 2147483647 {
		return "", fmt.Errorf("充值后余额超过客户端安全范围")
	}
	if _, e = tx.ExecContext(ctx, update, after, owner); e != nil {
		return "", e
	}
	b, _ := json.Marshal(map[string]any{"role": role, "account": account, "currency": currency, "before": before, "after": after, "mode": mode})
	result := string(b)
	if e = adminRecord(ctx, tx, key, "recharge", payload, result); e != nil {
		return "", e
	}
	return result, tx.Commit()
}

// Admin mail is minted explicitly by the operator, not a transfer from a player.
// It retains the tested one-stack attachment grammar and uses the normal claim
// transaction; requests do not directly place anything into a player's bag.
func (s *Store) AdminSendMail(ctx context.Context, key string, role int64, body string, assets MailAssets) (string, error) {
	if role <= 0 || strings.TrimSpace(body) == "" || len(body) > 1000 || len(assets.Items) > 1 || assets.Gold > 2147483647 {
		return "", fmt.Errorf("无效邮件")
	}
	for _, a := range assets.Items {
		if a.Equipment {
			if a.Template == 0 || a.Count == 0 || a.Count > 100 {
				return "", fmt.Errorf("装备附件数量须为1至100")
			}
			continue
		}
		_, _, ok := StackableSlotRange(a.Kind)
		if !ok || a.Space != 0 || a.Count == 0 || a.Count > 2147483647 || a.StackLimit > 0 && a.Count > a.StackLimit {
			return "", fmt.Errorf("附件未适配或数量超过源堆叠上限")
		}
	}
	raw, _ := json.Marshal(struct {
		Role   int64
		Body   string
		Assets MailAssets
	}{role, body, assets})
	payload := string(raw)
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return "", e
	}
	defer tx.Rollback()
	if r, ok, e := adminReplay(ctx, tx, key, "mail", payload); e != nil || ok {
		return r, e
	}
	if _, e = accountForCera(ctx, tx, role); e != nil {
		return "", e
	}
	var n int
	if e = tx.QueryRowContext(ctx, `SELECT count(*) FROM mail_text_v106 WHERE recipient_id=? AND state<>0`, role).Scan(&n); e != nil {
		return "", e
	}
	if n >= 255 {
		return "", fmt.Errorf("收件箱已满，未发送")
	}
	// Positive sender identity is required by the proven native mail projection;
	// recipient role identifies the local test mailbox, sender label is explicit.
	r, e := tx.ExecContext(ctx, `INSERT INTO mail_text_v106(sender_id,recipient_id,sender_name,body,created,state,request_key) VALUES(?,?,?, ?,?,1,?)`, role, role, "测试管理员", body, time.Now().Unix(), "admin:"+key)
	if e != nil {
		return "", e
	}
	id, e := r.LastInsertId()
	if e != nil {
		return "", e
	}
	if assets.Gold > 0 || len(assets.Items) > 0 {
		b, _ := json.Marshal(assets)
		if _, e = tx.ExecContext(ctx, `INSERT INTO mail_assets_v109(mail_id,payload) VALUES(?,?)`, id, string(b)); e != nil {
			return "", e
		}
	}
	b, _ := json.Marshal(map[string]any{"mail_id": id, "role": role, "status": "已入邮箱，待客户端领取"})
	result := string(b)
	if e = adminRecord(ctx, tx, key, "mail", payload, result); e != nil {
		return "", e
	}
	return result, tx.Commit()
}
