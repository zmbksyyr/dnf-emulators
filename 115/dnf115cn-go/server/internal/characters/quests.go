package characters

import (
	"context"
	"database/sql"
	"dnflocal/internal/catalog"
	"encoding/json"
	"fmt"
)

type QuestState struct {
	ID        uint16
	Status    string
	Remaining uint32
}
type QuestReceipt struct {
	Expert           *catalog.ExpertInitial `json:",omitempty"`
	Quest            uint16
	Experience, Gold uint32
	Total            uint64
	Level            byte
	Items            []Item
	Applied          bool
}

func (s *Store) OpenQuests(ctx context.Context) error {
	for _, q := range []string{
		`CREATE TABLE IF NOT EXISTS quests(character_id INTEGER NOT NULL,quest_id INTEGER NOT NULL,source TEXT NOT NULL,status TEXT NOT NULL,remaining INTEGER NOT NULL,PRIMARY KEY(character_id,quest_id))`,
		`CREATE TABLE IF NOT EXISTS quest_receipts(character_id INTEGER NOT NULL,quest_id INTEGER NOT NULL,source TEXT NOT NULL,receipt TEXT NOT NULL,PRIMARY KEY(character_id,quest_id))`,
		`CREATE TABLE IF NOT EXISTS wallets(character_id INTEGER PRIMARY KEY,gold INTEGER NOT NULL DEFAULT 0)`} {
		if _, e := s.db.ExecContext(ctx, q); e != nil {
			return e
		}
	}
	return nil
}

// TutorialCompleted mirrors the character.tutorial_completed=1 gate used by
// the old server's quest accept SQL (191102). This server records the same
// fact in tutorial_progress for the PVF source that owns the character.
func (s *Store) TutorialCompleted(ctx context.Context, id int64, source string) (bool, error) {
	if _, e := s.db.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS tutorial_progress(character_id INTEGER PRIMARY KEY,source TEXT NOT NULL,room INTEGER NOT NULL,complete INTEGER NOT NULL DEFAULT 0)`); e != nil {
		return false, e
	}
	var n int
	if e := s.db.QueryRowContext(ctx, "SELECT count(*) FROM tutorial_progress WHERE character_id=? AND source=? AND complete=1", id, source).Scan(&n); e != nil {
		return false, e
	}
	return n > 0, nil
}

// MarkTutorialComplete records the old server's character.tutorial_completed=1
// fact for this PVF source in the per-character tutorial_progress row.
func (s *Store) MarkTutorialComplete(ctx context.Context, id int64, source string) error {
	if _, e := s.db.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS tutorial_progress(character_id INTEGER PRIMARY KEY,source TEXT NOT NULL,room INTEGER NOT NULL,complete INTEGER NOT NULL DEFAULT 0)`); e != nil {
		return e
	}
	_, e := s.db.ExecContext(ctx, `INSERT INTO tutorial_progress(character_id,source,room,complete) VALUES(?,?,1,1) ON CONFLICT(character_id) DO UPDATE SET source=excluded.source,complete=1`, id, source)
	return e
}

func (s *Store) Quests(ctx context.Context, id int64, source string) ([]QuestState, error) {
	rows, e := s.db.QueryContext(ctx, "SELECT quest_id,status,remaining,source FROM quests WHERE character_id=? ORDER BY quest_id", id)
	if e != nil {
		return nil, e
	}
	defer rows.Close()
	var out []QuestState
	for rows.Next() {
		var q QuestState
		var src string
		if e = rows.Scan(&q.ID, &q.Status, &q.Remaining, &src); e != nil {
			return nil, e
		}
		if src != source {
			return nil, fmt.Errorf("quest source mismatch")
		}
		out = append(out, q)
	}
	return out, rows.Err()
}
func (s *Store) AcceptQuest(ctx context.Context, id int64, q uint16, source string, remaining uint32) error {
	r, e := s.db.ExecContext(ctx, `INSERT INTO quests VALUES(?,?,?,'accepted',?) ON CONFLICT(character_id,quest_id) DO UPDATE SET status='accepted',remaining=excluded.remaining WHERE quests.status='abandoned' AND quests.source=excluded.source`, id, q, source, remaining)
	if e != nil {
		return e
	}
	n, e := r.RowsAffected()
	if e == nil && n == 0 {
		return fmt.Errorf("quest already active or completed")
	}
	return e
}
func (s *Store) AbandonQuest(ctx context.Context, id int64, q uint16, source string) error {
	r, e := s.db.ExecContext(ctx, `UPDATE quests SET status='abandoned' WHERE character_id=? AND quest_id=? AND source=? AND status='accepted'`, id, q, source)
	if e != nil {
		return e
	}
	n, e := r.RowsAffected()
	if e == nil && n != 1 {
		return fmt.Errorf("quest not active")
	}
	return e
}
func (s *Store) ProgressQuest(ctx context.Context, id int64, q uint16, source string) error {
	_, e := s.db.ExecContext(ctx, `UPDATE quests SET remaining=0 WHERE character_id=? AND quest_id=? AND source=? AND status='accepted'`, id, q, source)
	return e
}
func (s *Store) Gold(ctx context.Context, id int64) (uint32, error) {
	var n uint32
	e := s.db.QueryRowContext(ctx, "SELECT gold FROM wallets WHERE character_id=?", id).Scan(&n)
	if e == sql.ErrNoRows {
		return 0, nil
	}
	return n, e
}

// All reward writes and completion share one transaction. A failed item grant
// rolls back XP/gold and the quest; a retry returns the existing receipt.
func (s *Store) FinishQuest(ctx context.Context, id int64, q uint16, source string, reward catalog.QuestReward, levelFor func(uint64) byte, materials ...catalog.QuestMaterial) (QuestReceipt, error) {
	out := QuestReceipt{Quest: q}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return out, e
	}
	defer tx.Rollback()
	var raw, src string
	e = tx.QueryRowContext(ctx, "SELECT source,receipt FROM quest_receipts WHERE character_id=? AND quest_id=?", id, q).Scan(&src, &raw)
	if e == nil {
		if src != source {
			return out, fmt.Errorf("receipt source mismatch")
		}
		e = json.Unmarshal([]byte(raw), &out)
		out.Applied = false
		return out, e
	}
	if e != sql.ErrNoRows {
		return out, e
	}
	var status string
	var remaining uint32
	e = tx.QueryRowContext(ctx, "SELECT source,status,remaining FROM quests WHERE character_id=? AND quest_id=?", id, q).Scan(&src, &status, &remaining)
	if e != nil {
		return out, e
	}
	if src != source || status != "accepted" || remaining != 0 {
		return out, fmt.Errorf("quest objective incomplete")
	}
	if reward.Expert != nil {
		if e = commitExpertJob(ctx, tx, id, source, *reward.Expert); e != nil {
			return out, e
		}
		out.Expert = reward.Expert
	}
	// Debit only inside the same transaction as rewards/completion. Receipt
	// replay above returns before this block and cannot consume a second time.
	for _, material := range materials {
		if material.Template == 0 || material.Amount == 0 {
			return out, fmt.Errorf("invalid delivery material")
		}
		rows, e := tx.QueryContext(ctx, "SELECT slot,quantity FROM stackable_items WHERE character_id=? AND template=? ORDER BY slot", id, material.Template)
		if e != nil {
			return out, e
		}
		type part struct {
			slot     uint16
			quantity uint32
		}
		var parts []part
		var total uint64
		for rows.Next() {
			var p part
			if e = rows.Scan(&p.slot, &p.quantity); e != nil {
				rows.Close()
				return out, e
			}
			parts = append(parts, p)
			total += uint64(p.quantity)
		}
		e = rows.Err()
		rows.Close()
		if e != nil {
			return out, e
		}
		if total < uint64(material.Amount) {
			return out, fmt.Errorf("delivery item %d insufficient", material.Template)
		}
		left := material.Amount
		for _, p := range parts {
			if left == 0 {
				break
			}
			take := left
			if take > p.quantity {
				take = p.quantity
			}
			if _, e = tx.ExecContext(ctx, "UPDATE stackable_items SET quantity=quantity-? WHERE character_id=? AND slot=?", take, id, p.slot); e != nil {
				return out, e
			}
			if _, e = tx.ExecContext(ctx, "DELETE FROM stackable_items WHERE character_id=? AND slot=? AND quantity=0", id, p.slot); e != nil {
				return out, e
			}
			left -= take
		}
	}
	used := map[int]bool{}
	rows, e := tx.QueryContext(ctx, "SELECT slot FROM items WHERE character_id=? AND space=0", id)
	if e != nil {
		return out, e
	}
	for rows.Next() {
		var n int
		if e = rows.Scan(&n); e != nil {
			rows.Close()
			return out, e
		}
		used[n] = true
	}
	e = rows.Err()
	rows.Close()
	if e != nil {
		return out, e
	}
	count := 0
	for _, a := range reward.Items {
		if a.Stackable {
			lo, hi, ok := StackableSlotRange(a.Kind)
			if !ok {
				return out, fmt.Errorf("unsupported quest reward page %q", a.Kind)
			}
			rows, e := grantQuestStack(ctx, tx, id, a.Template, a.Amount, a.StackLimit, [2]uint16{lo, hi})
			if e != nil {
				return out, e
			}
			out.Items = append(out.Items, rows...)
			continue
		}
		if a.StackLimit > 0 {
			rows, e := grantQuestStack(ctx, tx, id, a.Template, a.Amount, a.StackLimit)
			if e != nil {
				return out, e
			}
			out.Items = append(out.Items, rows...)
			continue
		}
		if a.Amount > 56 {
			return out, fmt.Errorf("too many equipment rewards")
		}
		for j := uint32(0); j < a.Amount; j++ {
			slot := 9
			for slot <= 64 && used[slot] {
				slot++
			}
			if slot > 64 {
				return out, fmt.Errorf("equipment bag full")
			}
			used[slot] = true
			origin := fmt.Sprintf("quest:%d:%d:%d", id, q, count)
			count++
			r, e := tx.ExecContext(ctx, "INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(?,0,?,?,?,?)", id, slot, a.Template, a.Durability, origin)
			if e != nil {
				return out, e
			}
			iid, e := r.LastInsertId()
			if e != nil {
				return out, e
			}
			out.Items = append(out.Items, Item{ID: iid, Slot: uint16(slot), Template: a.Template, Durability: a.Durability})
		}
	}
	var balance uint64
	if e = tx.QueryRowContext(ctx, "SELECT coalesce(max(gold),0) FROM wallets WHERE character_id=?", id).Scan(&balance); e != nil {
		return out, e
	}
	if balance+uint64(reward.Gold) > uint64(^uint32(0)) {
		return out, fmt.Errorf("gold balance exceeds native capacity")
	}
	for _, stmt := range []struct {
		q string
		v []any
	}{
		{"INSERT INTO experience VALUES(?,?) ON CONFLICT(character_id) DO UPDATE SET total=total+excluded.total", []any{id, reward.Experience}},
		// 同 gold_drop.go:显式列名,否则钱包表加了点券列之后这句会因列数不匹配而失败。
		{"INSERT INTO wallets(character_id,gold) VALUES(?,?) ON CONFLICT(character_id) DO UPDATE SET gold=gold+excluded.gold", []any{id, reward.Gold}},
		{"UPDATE quests SET status='completed' WHERE character_id=? AND quest_id=?", []any{id, q}},
	} {
		if _, e = tx.ExecContext(ctx, stmt.q, stmt.v...); e != nil {
			return out, e
		}
	}
	if e = tx.QueryRowContext(ctx, "SELECT total FROM experience WHERE character_id=?", id).Scan(&out.Total); e != nil {
		return out, e
	}
	out.Level = levelFor(out.Total)
	out.Experience, out.Gold = reward.Experience, reward.Gold
	if _, e = tx.ExecContext(ctx, "UPDATE characters SET level=? WHERE id=?", out.Level, id); e != nil {
		return out, e
	}
	b, e := json.Marshal(out)
	if e != nil {
		return out, e
	}
	if _, e = tx.ExecContext(ctx, "INSERT INTO quest_receipts VALUES(?,?,?,?)", id, q, source, string(b)); e != nil {
		return out, e
	}
	if e = tx.Commit(); e != nil {
		return out, e
	}
	out.Applied = true
	return out, nil
}
