package characters

import (
	"context"
	"database/sql"
	"fmt"
)

type Item struct {
	ID                 int64
	Space              byte
	Slot               uint16
	Template           uint32
	Durability         uint16
	Quantity           uint32
	RandomOptionCount  byte
	RandomOptionTypes  [3]byte
	RandomOptionValue1 [3]byte
	RandomOptionValue2 [3]byte
	// State is the 212-byte item state stored in item_growth for equipment
	// that has entered the amplification growth channel. Stackable rows have
	// no state and leave this nil.
	State []byte
}

func (s *Store) TotalExperience(ctx context.Context, role int64) (uint64, error) {
	var xp uint64
	e := s.db.QueryRowContext(ctx, "SELECT total FROM experience WHERE character_id=?", role).Scan(&xp)
	if e == sql.ErrNoRows {
		return 0, nil
	}
	return xp, e
}

func (s *Store) OpenGameplay(ctx context.Context) error {
	for _, q := range []string{
		`CREATE TABLE IF NOT EXISTS items(id INTEGER PRIMARY KEY AUTOINCREMENT,character_id INTEGER NOT NULL,space INTEGER NOT NULL,slot INTEGER NOT NULL,template INTEGER NOT NULL,durability INTEGER NOT NULL,origin TEXT NOT NULL UNIQUE,UNIQUE(character_id,space,slot))`,
		`CREATE TABLE IF NOT EXISTS item_random_options(item_id INTEGER PRIMARY KEY,option_count INTEGER NOT NULL,type0 INTEGER NOT NULL,type1 INTEGER NOT NULL,type2 INTEGER NOT NULL,value10 INTEGER NOT NULL,value11 INTEGER NOT NULL,value12 INTEGER NOT NULL,value20 INTEGER NOT NULL,value21 INTEGER NOT NULL,value22 INTEGER NOT NULL,source TEXT NOT NULL)`,
		`CREATE TABLE IF NOT EXISTS experience(character_id INTEGER PRIMARY KEY,total INTEGER NOT NULL DEFAULT 0)`,
		`CREATE TABLE IF NOT EXISTS gameplay_events(event_key TEXT PRIMARY KEY,character_id INTEGER NOT NULL,experience_delta INTEGER NOT NULL)`} {
		if _, e := s.db.ExecContext(ctx, q); e != nil {
			return e
		}
	}
	if _, e := s.db.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS tutorial_progress(character_id INTEGER PRIMARY KEY,source TEXT NOT NULL,room INTEGER NOT NULL,complete INTEGER NOT NULL DEFAULT 0)`); e != nil {
		return e
	}
	for _, q := range []string{`CREATE TABLE IF NOT EXISTS stackable_items(character_id INTEGER NOT NULL,slot INTEGER NOT NULL,template INTEGER NOT NULL,quantity INTEGER NOT NULL,PRIMARY KEY(character_id,slot))`, `CREATE TABLE IF NOT EXISTS stackable_pickups(origin TEXT PRIMARY KEY,character_id INTEGER NOT NULL,slot INTEGER NOT NULL,template INTEGER NOT NULL)`} {
		if _, e := s.db.ExecContext(ctx, q); e != nil {
			return e
		}
	}
	// item_growth holds the 212-byte equipment state channel keyed by the
	// stable items.id. item_use_replay records the first successful request
	// for a packet operation key so retries return the stored response without
	// charging the book or changing state a second time.
	for _, q := range []string{
		`CREATE TABLE IF NOT EXISTS item_growth(item_id INTEGER PRIMARY KEY,character_id INTEGER NOT NULL,state BLOB NOT NULL CHECK(length(state)=212),updated_at TEXT NOT NULL)`,
		`CREATE TABLE IF NOT EXISTS item_use_replay(character_id INTEGER NOT NULL,operation_key TEXT NOT NULL,request_hash BLOB NOT NULL,response BLOB NOT NULL,created_at TEXT NOT NULL,PRIMARY KEY(character_id,operation_key))`,
	} {
		if _, e := s.db.ExecContext(ctx, q); e != nil {
			return e
		}
	}
	return nil
}

func (s *Store) TutorialRoom(ctx context.Context, role int64, source string) (uint32, error) {
	var room uint32
	var saved string
	e := s.db.QueryRowContext(ctx, "SELECT source,room FROM tutorial_progress WHERE character_id=? AND complete=0", role).Scan(&saved, &room)
	if e == sql.ErrNoRows {
		return 0, nil
	}
	if e != nil {
		return 0, e
	}
	if saved != source {
		return 0, fmt.Errorf("tutorial source changed")
	}
	return room, nil
}
func (s *Store) SaveTutorialRoom(ctx context.Context, role int64, source string, room uint32) error {
	_, e := s.db.ExecContext(ctx, "INSERT INTO tutorial_progress(character_id,source,room) VALUES(?,?,?) ON CONFLICT(character_id) DO UPDATE SET room=excluded.room WHERE tutorial_progress.source=excluded.source AND tutorial_progress.complete=0", role, source, room)
	return e
}
func (s *Store) Items(ctx context.Context, role int64) ([]Item, error) {
	rows, e := s.db.QueryContext(ctx, `SELECT i.id,i.space,i.slot,i.template,i.durability,0,
		coalesce(r.option_count,0),coalesce(r.type0,0),coalesce(r.type1,0),coalesce(r.type2,0),
		coalesce(r.value10,0),coalesce(r.value11,0),coalesce(r.value12,0),coalesce(r.value20,0),coalesce(r.value21,0),coalesce(r.value22,0),
		g.state
		FROM items i LEFT JOIN item_random_options r ON r.item_id=i.id LEFT JOIN item_growth g ON g.item_id=i.id AND g.character_id=i.character_id
		WHERE i.character_id=?
		UNION ALL SELECT 0,0,slot,template,0,quantity,0,0,0,0,0,0,0,0,0,0,NULL FROM stackable_items WHERE character_id=? ORDER BY 2,3`, role, role)
	if e != nil {
		return nil, e
	}
	defer rows.Close()
	var out []Item
	for rows.Next() {
		var i Item
		var count, t0, t1, t2, a0, a1, a2, b0, b1, b2 uint8
		var state []byte
		if e = rows.Scan(&i.ID, &i.Space, &i.Slot, &i.Template, &i.Durability, &i.Quantity, &count, &t0, &t1, &t2, &a0, &a1, &a2, &b0, &b1, &b2, &state); e != nil {
			return nil, e
		}
		if len(state) == 212 {
			i.State = append([]byte(nil), state...)
		} else if len(state) != 0 {
			return nil, fmt.Errorf("character %d item %d has growth state length %d (want 212)", role, i.ID, len(state))
		}
		i.RandomOptionCount = byte(count)
		i.RandomOptionTypes = [3]byte{byte(t0), byte(t1), byte(t2)}
		i.RandomOptionValue1 = [3]byte{byte(a0), byte(a1), byte(a2)}
		i.RandomOptionValue2 = [3]byte{byte(b0), byte(b1), byte(b2)}
		out = append(out, i)
	}
	return out, rows.Err()
}
func (s *Store) Collect(ctx context.Context, role int64, origin string, template uint32, durability uint16) (Item, error) {
	var i Item
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return i, e
	}
	defer tx.Rollback()
	e = tx.QueryRowContext(ctx, "SELECT id,space,slot,template,durability FROM items WHERE origin=? AND character_id=?", origin, role).Scan(&i.ID, &i.Space, &i.Slot, &i.Template, &i.Durability)
	if e == nil {
		if i.Template != template {
			return i, fmt.Errorf("pickup receipt conflict")
		}
		return i, tx.Commit()
	}
	if e != sql.ErrNoRows {
		return i, e
	}
	slots, e := tx.QueryContext(ctx, "SELECT slot FROM items WHERE character_id=? AND space=0", role)
	if e != nil {
		return i, e
	}
	used := map[int]bool{}
	for slots.Next() {
		var n int
		if e = slots.Scan(&n); e != nil {
			slots.Close()
			return i, e
		}
		used[n] = true
	}
	e = slots.Err()
	slots.Close()
	if e != nil {
		return i, e
	}
	slot := 9
	for slot <= 64 && used[slot] {
		slot++
	}
	if slot > 64 {
		return i, fmt.Errorf("equipment bag full")
	}
	res, e := tx.ExecContext(ctx, "INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(?,0,?,?,?,?)", role, slot, template, durability, origin)
	if e != nil {
		return i, e
	}
	id, e := res.LastInsertId()
	if e != nil {
		return i, e
	}
	i = Item{ID: id, Slot: uint16(slot), Template: template, Durability: durability}
	return i, tx.Commit()
}
func (s *Store) MoveItem(ctx context.Context, role int64, fromSpace byte, fromSlot uint16, toSpace byte, toSlot uint16, template uint32) (Item, error) {
	var i Item
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return i, e
	}
	defer tx.Rollback()
	e = tx.QueryRowContext(ctx, "SELECT id,space,slot,template,durability FROM items WHERE character_id=? AND space=? AND slot=?", role, fromSpace, fromSlot).Scan(&i.ID, &i.Space, &i.Slot, &i.Template, &i.Durability)
	if e != nil {
		return i, e
	}
	if template != 0 && template != i.Template {
		return i, fmt.Errorf("stale source item")
	}
	var occupied int
	if e = tx.QueryRowContext(ctx, "SELECT count(*) FROM items WHERE character_id=? AND space=? AND slot=?", role, toSpace, toSlot).Scan(&occupied); e != nil {
		return i, e
	}
	if occupied != 0 {
		return i, fmt.Errorf("target slot occupied")
	}
	if _, e = tx.ExecContext(ctx, "UPDATE items SET space=?,slot=? WHERE id=?", toSpace, toSlot, i.ID); e != nil {
		return i, e
	}
	i.Space, i.Slot = toSpace, toSlot
	return i, tx.Commit()
}

type EquipmentSwapResult struct {
	SourceMoved      Item
	DestinationMoved Item
	DestinationHad   bool
}

// SwapEquipmentSlots moves an equipment instance into an empty endpoint or
// exchanges two occupied endpoints in one transaction. Both client-provided
// template identities are checked before any row changes.
func (s *Store) SwapEquipmentSlots(ctx context.Context, role int64, fromSpace byte, fromSlot uint16, toSpace byte, toSlot uint16, sourceTemplate, destinationTemplate uint32) (EquipmentSwapResult, error) {
	var out EquipmentSwapResult
	if fromSpace == toSpace && fromSlot == toSlot {
		return out, fmt.Errorf("identical equipment endpoints")
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return out, e
	}
	defer tx.Rollback()
	query := func(space byte, slot uint16) (Item, bool, error) {
		var item Item
		e := tx.QueryRowContext(ctx, "SELECT id,space,slot,template,durability FROM items WHERE character_id=? AND space=? AND slot=?", role, space, slot).Scan(&item.ID, &item.Space, &item.Slot, &item.Template, &item.Durability)
		if e == sql.ErrNoRows {
			return item, false, nil
		}
		return item, e == nil, e
	}
	source, present, e := query(fromSpace, fromSlot)
	if e != nil {
		return out, e
	}
	if !present {
		return out, fmt.Errorf("source equipment absent")
	}
	// 客户端给的模板号只是"它以为那一格里是什么"。它进游戏时拿到的清单可能与存档
	// 不一致——2026-09-17 实测:空间 1 里三件同模板武器装扮,入口只推了一件,客户端
	// 以为另外两格是空的,于是拖动时把空的那一头写成 `id=0`,被这里以
	// `stale destination equipment` 拒掉(44 连拒,用户看到的是"装扮栏摆不动、
	// 装不上")。**存档才是事实**:客户端报 0 时按存档走,应答里再把两格的真实记录
	// 推回去让它自己收敛;报了一个对不上的非 0 号才拒(真正的重放/过期请求)。
	if sourceTemplate != 0 && source.Template != sourceTemplate {
		return out, fmt.Errorf("stale source equipment")
	}
	destination, destinationHad, e := query(toSpace, toSlot)
	if e != nil {
		return out, e
	}
	if destinationTemplate != 0 && (!destinationHad || destination.Template != destinationTemplate) {
		return out, fmt.Errorf("stale destination equipment")
	}
	if _, e = tx.ExecContext(ctx, "UPDATE items SET space=255,slot=-1 WHERE id=?", source.ID); e != nil {
		return out, e
	}
	if destinationHad {
		if _, e = tx.ExecContext(ctx, "UPDATE items SET space=?,slot=? WHERE id=?", fromSpace, fromSlot, destination.ID); e != nil {
			return out, e
		}
		destination.Space, destination.Slot = fromSpace, fromSlot
	}
	if _, e = tx.ExecContext(ctx, "UPDATE items SET space=?,slot=? WHERE id=?", toSpace, toSlot, source.ID); e != nil {
		return out, e
	}
	source.Space, source.Slot = toSpace, toSlot
	out = EquipmentSwapResult{SourceMoved: source, DestinationMoved: destination, DestinationHad: destinationHad}
	return out, tx.Commit()
}
func (s *Store) AddExperience(ctx context.Context, role int64, key string, delta uint64, levelFor func(uint64) byte) (uint64, bool, error) {
	if delta > 1<<40 {
		return 0, false, fmt.Errorf("invalid experience grant")
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return 0, false, e
	}
	defer tx.Rollback()
	if _, e = tx.ExecContext(ctx, "INSERT OR IGNORE INTO experience(character_id,total) VALUES(?,0)", role); e != nil {
		return 0, false, e
	}
	res, e := tx.ExecContext(ctx, "INSERT OR IGNORE INTO gameplay_events(event_key,character_id,experience_delta) VALUES(?,?,?)", key, role, delta)
	if e != nil {
		return 0, false, e
	}
	n, e := res.RowsAffected()
	if e != nil {
		return 0, false, e
	}
	if n == 1 {
		if _, e = tx.ExecContext(ctx, "UPDATE experience SET total=total+? WHERE character_id=?", delta, role); e != nil {
			return 0, false, e
		}
	}
	var xp uint64
	if e = tx.QueryRowContext(ctx, "SELECT total FROM experience WHERE character_id=?", role).Scan(&xp); e != nil {
		return 0, false, e
	}
	if levelFor != nil {
		if _, e = tx.ExecContext(ctx, "UPDATE characters SET level=? WHERE id=?", levelFor(xp), role); e != nil {
			return 0, false, e
		}
	}
	return xp, n == 1, tx.Commit()
}
