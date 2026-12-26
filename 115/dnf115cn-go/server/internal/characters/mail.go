package characters

import (
	"context"
	"database/sql"
	"encoding/json"
	"fmt"
	"strings"
)

// Mail storage shares the existing SQLite transaction owner with wallets.
// Text and asset escrow share a transaction owner. COD is not supported.
type Mail struct {
	ID           uint64
	SenderID     int64
	Sender, Body string
	Created      uint32
	State        uint16
	Assets       MailAssets
}

func (s *Store) OpenMail(ctx context.Context) error {
	_, e := s.db.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS mail_text_v106(
 id INTEGER PRIMARY KEY AUTOINCREMENT,sender_id INTEGER NOT NULL,recipient_id INTEGER NOT NULL,
 sender_name TEXT NOT NULL,body TEXT NOT NULL,created INTEGER NOT NULL,state INTEGER NOT NULL DEFAULT 1,
 request_key TEXT NOT NULL UNIQUE); CREATE INDEX IF NOT EXISTS mail_text_v106_recipient ON mail_text_v106(recipient_id,state,id)`)
	if e != nil {
		return e
	}
	return s.openMailAssets(ctx)
}
func (s *Store) MailRecipient(ctx context.Context, name string) (Role, error) {
	var r Role
	e := s.db.QueryRowContext(ctx, `SELECT id,name,profession,level,options FROM characters WHERE name_key=? AND account=?`, strings.ToLower(name), "local-stage1").Scan(&r.ID, &r.Name, &r.Profession, &r.Level, &r.Options)
	r.Growth = CreationGrowth(r.Options)
	r.Mode = CharacterMode(r.Options)
	return r, e
}
func (s *Store) SendTextMail(ctx context.Context, sender int64, recipient, body, key string, created uint32, postage uint32) (uint64, error) {
	if sender <= 0 || recipient == "" || body == "" || key == "" || created == 0 {
		return 0, fmt.Errorf("invalid text mail")
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return 0, e
	}
	defer tx.Rollback()
	var previous uint64
	var oldSender int64
	var oldBody, oldRecipient string
	e = tx.QueryRowContext(ctx, `SELECT m.id,m.sender_id,m.body,c.name FROM mail_text_v106 m JOIN characters c ON c.id=m.recipient_id WHERE m.request_key=?`, key).Scan(&previous, &oldSender, &oldBody, &oldRecipient)
	if e == nil {
		if oldSender != sender || oldBody != body || !strings.EqualFold(oldRecipient, recipient) {
			return 0, fmt.Errorf("mail receipt conflict")
		}
		return previous, tx.Commit()
	}
	if e != sql.ErrNoRows {
		return 0, e
	}
	var from string
	var to int64
	if e = tx.QueryRowContext(ctx, "SELECT name FROM characters WHERE id=? AND account=?", sender, "local-stage1").Scan(&from); e != nil {
		return 0, e
	}
	if e = tx.QueryRowContext(ctx, "SELECT id FROM characters WHERE name_key=? AND account=?", strings.ToLower(recipient), "local-stage1").Scan(&to); e != nil {
		return 0, e
	}
	if to == sender {
		return 0, fmt.Errorf("self mail unsupported")
	}
	var count int
	if e = tx.QueryRowContext(ctx, "SELECT count(*) FROM mail_text_v106 WHERE recipient_id=? AND state<>0", to).Scan(&count); e != nil {
		return 0, e
	}
	// 255 is the summary-count wire width, not an invented gameplay quota.
	if count >= 255 {
		return 0, fmt.Errorf("mailbox wire page full")
	}
	result, e := tx.ExecContext(ctx, "UPDATE wallets SET gold=gold-? WHERE character_id=? AND gold>=?", postage, sender, postage)
	if e != nil {
		return 0, e
	}
	n, e := result.RowsAffected()
	if e != nil {
		return 0, e
	}
	if n != 1 {
		return 0, fmt.Errorf("insufficient postage")
	}
	result, e = tx.ExecContext(ctx, "INSERT INTO mail_text_v106(sender_id,recipient_id,sender_name,body,created,state,request_key) VALUES(?,?,?,?,?,1,?)", sender, to, from, body, created, key)
	if e != nil {
		return 0, e
	}
	id, e := result.LastInsertId()
	if e != nil {
		return 0, e
	}
	return uint64(id), tx.Commit()
}
func (s *Store) Mails(ctx context.Context, role int64) ([]Mail, error) {
	rows, e := s.db.QueryContext(ctx, "SELECT m.id,m.sender_id,m.sender_name,m.body,m.created,m.state,coalesce(a.payload,''),coalesce(a.claimed,1) FROM mail_text_v106 m LEFT JOIN mail_assets_v109 a ON a.mail_id=m.id WHERE recipient_id=? AND state<>0 ORDER BY m.id", role)
	if e != nil {
		return nil, e
	}
	defer rows.Close()
	var out []Mail
	for rows.Next() {
		var m Mail
		var raw string
		var claimed int
		if e = rows.Scan(&m.ID, &m.SenderID, &m.Sender, &m.Body, &m.Created, &m.State, &raw, &claimed); e != nil {
			return nil, e
		}
		if claimed == 0 && raw != "" {
			if e = json.Unmarshal([]byte(raw), &m.Assets); e != nil {
				return nil, e
			}
		}
		out = append(out, m)
	}
	return out, rows.Err()
}
