package characters

import (
	"context"
	"database/sql"
	"encoding/json"
	"fmt"
	"strings"
)

type MailAttachment struct {
	Equipment, Avatar                  bool
	Durability                         uint16
	Space                              byte
	Slot                               uint16
	Template, Count, StackLimit, Price uint32
	Kind                               string
}
type MailAssets struct {
	Gold  uint32
	Items []MailAttachment
}

func (s *Store) openMailAssets(ctx context.Context) error {
	_, e := s.db.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS mail_assets_v109(mail_id INTEGER PRIMARY KEY,payload TEXT NOT NULL,claimed INTEGER NOT NULL DEFAULT 0)`)
	return e
}
func (s *Store) SendAssetMail(ctx context.Context, sender int64, recipient, body, key string, created uint32, postage uint32, assets MailAssets) (uint64, error) {
	if assets.Gold == 0 && len(assets.Items) == 0 {
		return s.SendTextMail(ctx, sender, recipient, body, key, created, postage)
	}
	if sender <= 0 || key == "" || created == 0 || len(assets.Items) > 1 {
		return 0, fmt.Errorf("invalid mail asset request")
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return 0, e
	}
	defer tx.Rollback()
	payload, e := json.Marshal(assets)
	if e != nil {
		return 0, e
	}
	var old uint64
	var oldSender int64
	var oldRecipient, oldBody, oldPayload string
	e = tx.QueryRowContext(ctx, `SELECT m.id,m.sender_id,c.name,m.body,a.payload FROM mail_text_v106 m JOIN mail_assets_v109 a ON a.mail_id=m.id JOIN characters c ON c.id=m.recipient_id WHERE request_key=?`, key).Scan(&old, &oldSender, &oldRecipient, &oldBody, &oldPayload)
	if e == nil {
		if oldSender != sender || !strings.EqualFold(oldRecipient, recipient) || oldBody != body || oldPayload != string(payload) {
			return 0, fmt.Errorf("mail receipt conflict")
		}
		return old, tx.Commit()
	}
	if e != sql.ErrNoRows {
		return 0, e
	}
	var from string
	var to int64
	if e = tx.QueryRowContext(ctx, "SELECT name FROM characters WHERE id=? AND account='local-stage1'", sender).Scan(&from); e != nil {
		return 0, e
	}
	if e = tx.QueryRowContext(ctx, "SELECT id FROM characters WHERE name_key=? AND account='local-stage1'", strings.ToLower(recipient)).Scan(&to); e != nil {
		return 0, e
	}
	if sender == to {
		return 0, fmt.Errorf("self mail")
	}
	var count int
	if e = tx.QueryRowContext(ctx, "SELECT count(*) FROM mail_text_v106 WHERE recipient_id=? AND state<>0", to).Scan(&count); e != nil {
		return 0, e
	}
	if count >= 255 {
		return 0, fmt.Errorf("mail page full")
	}
	debit := uint64(postage) + uint64(assets.Gold)
	if debit > uint64(^uint32(0)) {
		return 0, fmt.Errorf("mail debit overflow")
	}
	r, e := tx.ExecContext(ctx, "UPDATE wallets SET gold=gold-? WHERE character_id=? AND gold>=?", debit, sender, debit)
	if e != nil {
		return 0, e
	}
	n, e := r.RowsAffected()
	if e != nil {
		return 0, e
	}
	if n != 1 {
		return 0, fmt.Errorf("insufficient mail gold")
	}
	for _, a := range assets.Items {
		lo, hi, ok := StackableSlotRange(a.Kind)
		if !ok || a.Space != 0 || a.Slot < lo || a.Slot > hi || a.Count == 0 {
			return 0, fmt.Errorf("unsupported mail attachment")
		}
		r, e = tx.ExecContext(ctx, "UPDATE stackable_items SET quantity=quantity-? WHERE character_id=? AND slot=? AND template=? AND quantity>=?", a.Count, sender, a.Slot, a.Template, a.Count)
		if e != nil {
			return 0, e
		}
		n, e = r.RowsAffected()
		if e != nil {
			return 0, e
		}
		if n != 1 {
			return 0, fmt.Errorf("mail attachment mismatch")
		}
		if _, e = tx.ExecContext(ctx, "DELETE FROM stackable_items WHERE character_id=? AND slot=? AND quantity=0", sender, a.Slot); e != nil {
			return 0, e
		}
	}
	r, e = tx.ExecContext(ctx, "INSERT INTO mail_text_v106(sender_id,recipient_id,sender_name,body,created,state,request_key) VALUES(?,?,?,?,?,1,?)", sender, to, from, body, created, key)
	if e != nil {
		return 0, e
	}
	id, e := r.LastInsertId()
	if e != nil {
		return 0, e
	}
	if _, e = tx.ExecContext(ctx, "INSERT INTO mail_assets_v109(mail_id,payload) VALUES(?,?)", id, string(payload)); e != nil {
		return 0, e
	}
	return uint64(id), tx.Commit()
}
func (s *Store) ClaimMailAssets(ctx context.Context, role int64, ids []uint64) error {
	if len(ids) == 0 {
		return fmt.Errorf("empty mail claim")
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return e
	}
	defer tx.Rollback()
	for _, id := range ids {
		var raw string
		var claimed int
		e = tx.QueryRowContext(ctx, `SELECT a.payload,a.claimed FROM mail_assets_v109 a JOIN mail_text_v106 m ON m.id=a.mail_id WHERE m.id=? AND m.recipient_id=? AND m.state<>0`, id, role).Scan(&raw, &claimed)
		if e != nil {
			return e
		}
		if claimed != 0 {
			continue
		}
		var assets MailAssets
		if e = json.Unmarshal([]byte(raw), &assets); e != nil {
			return e
		}
		used, e := usedBagSlots(ctx, tx, role)
		if e != nil {
			return e
		}
		for _, a := range assets.Items {
			if a.Equipment {
				if a.Count == 0 || a.Count > 100 {
					return fmt.Errorf("equipment mail count outside bounded batch")
				}
				for n := uint32(0); n < a.Count; n++ {
					origin := fmt.Sprintf("mail:%d:%d:%d", id, a.Template, n)
					if a.Avatar {
						_, e = placeAvatar(ctx, tx, role, a.Template, origin)
					} else {
						_, e = placeEquipment(ctx, tx, role, a.Template, a.Durability, origin, used)
					}
					if e != nil {
						return e
					}
				}
				continue
			}
			lo, hi, ok := StackableSlotRange(a.Kind)
			if !ok {
				return fmt.Errorf("mail attachment page unresolved")
			}
			if _, e = placeStackable(ctx, tx, role, a.Template, a.Count, a.StackLimit, lo, hi, used); e != nil {
				return e
			}
		}
		if _, e = tx.ExecContext(ctx, "INSERT INTO wallets(character_id,gold) VALUES(?,0) ON CONFLICT(character_id) DO NOTHING", role); e != nil {
			return e
		}
		r, e := tx.ExecContext(ctx, "UPDATE wallets SET gold=gold+? WHERE character_id=? AND gold+?<=4294967295", assets.Gold, role, assets.Gold)
		if e != nil {
			return e
		}
		n, e := r.RowsAffected()
		if e != nil {
			return e
		}
		if n != 1 {
			return fmt.Errorf("mail wallet overflow")
		}
		if _, e = tx.ExecContext(ctx, "UPDATE mail_assets_v109 SET claimed=1 WHERE mail_id=?", id); e != nil {
			return e
		}
		if _, e = tx.ExecContext(ctx, "UPDATE mail_text_v106 SET state=2 WHERE id=?", id); e != nil {
			return e
		}
	}
	return tx.Commit()
}
