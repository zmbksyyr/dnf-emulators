package characters

import (
	"context"
	"database/sql"
	"fmt"
	"strconv"
	"strings"
)

// UpgradePotionEffect is one active upgrade-potion effect (op257 NOTI source).
type UpgradePotionEffect struct {
	Mode       byte
	Item       uint32
	Group      int
	Bonus      int
	DurationMs int
	UntilMs    int64
}

// RemainingSeconds mirrors Cn110UpgradePotionTimers: ceil((until-now)/1000).
func (e UpgradePotionEffect) RemainingSeconds(nowMs int64) int32 {
	rem := e.UntilMs - nowMs
	if rem <= 0 {
		return 0
	}
	return int32((rem + 999) / 1000)
}

// UpgradePotionCooldownKey formats the persistent effect key from recovered
// Cn110UpgradePotionStore: upgrade-potion:{mode}:{item}:{group}:{bonus}:{duration}.
func UpgradePotionCooldownKey(mode byte, item uint32, group, bonus, duration int) string {
	return fmt.Sprintf("upgrade-potion:%d:%d:%d:%d:%d", mode, item, group, bonus, duration)
}

// UpgradePotionUse describes one op44 upgrade-potion activation.
type UpgradePotionUse struct {
	Role       int64
	Slot       uint16
	Template   uint32
	Mode       byte
	Group      int
	Bonus      int
	DurationMs int
	NowMs      int64
}

type upgradePotionQueryer interface {
	QueryContext(ctx context.Context, query string, args ...any) (*sql.Rows, error)
}

// OpenUpgradePotionState creates the persistent cooldown/effect table. It is
// created on startup alongside OpenSelectionState and is idempotent.
func (s *Store) OpenUpgradePotionState(ctx context.Context) error {
	if s == nil || s.db == nil {
		return fmt.Errorf("upgrade potion: store unavailable")
	}
	_, err := s.db.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS character_item_cooldown(
		character_id INTEGER NOT NULL,
		cooldown_key TEXT NOT NULL,
		until_ms INTEGER NOT NULL,
		PRIMARY KEY(character_id, cooldown_key)
	)`)
	if err != nil {
		return fmt.Errorf("upgrade potion: create character_item_cooldown: %w", err)
	}
	return nil
}

func parseUpgradePotionKey(key string) (mode byte, item uint32, group, bonus, duration int, ok bool) {
	parts := strings.Split(key, ":")
	if len(parts) != 6 || parts[0] != "upgrade-potion" {
		return 0, 0, 0, 0, 0, false
	}
	m, err := strconv.Atoi(parts[1])
	if err != nil || (m != 0 && m != 1) {
		return 0, 0, 0, 0, 0, false
	}
	it, err := strconv.ParseUint(parts[2], 10, 32)
	if err != nil || it == 0 {
		return 0, 0, 0, 0, 0, false
	}
	g, err := strconv.Atoi(parts[3])
	if err != nil || g < 0 {
		return 0, 0, 0, 0, 0, false
	}
	b, err := strconv.Atoi(parts[4])
	if err != nil || b < 1 || b > 100000 {
		return 0, 0, 0, 0, 0, false
	}
	d, err := strconv.Atoi(parts[5])
	if err != nil || d < 1 {
		return 0, 0, 0, 0, 0, false
	}
	return byte(m), uint32(it), g, b, d, true
}

func readActiveUpgradePotion(ctx context.Context, q upgradePotionQueryer, role int64, mode byte, nowMs int64) (UpgradePotionEffect, bool, error) {
	if mode > 1 {
		return UpgradePotionEffect{}, false, fmt.Errorf("upgrade potion: invalid mode %d", mode)
	}
	rows, err := q.QueryContext(ctx, `SELECT cooldown_key,until_ms FROM character_item_cooldown
		WHERE character_id=? AND cooldown_key GLOB ? AND until_ms>?`, role, fmt.Sprintf("upgrade-potion:%d:*", mode), nowMs)
	if err != nil {
		return UpgradePotionEffect{}, false, err
	}
	defer rows.Close()
	var result UpgradePotionEffect
	found := false
	for rows.Next() {
		var key string
		var until int64
		if err := rows.Scan(&key, &until); err != nil {
			return UpgradePotionEffect{}, false, err
		}
		km, item, group, bonus, dur, ok := parseUpgradePotionKey(key)
		if !ok || km != mode {
			return UpgradePotionEffect{}, false, fmt.Errorf("upgrade potion: invalid active effect key %q", key)
		}
		if until-int64(dur) > nowMs {
			return UpgradePotionEffect{}, false, fmt.Errorf("upgrade potion: effect key %q starts in the future", key)
		}
		if found {
			return UpgradePotionEffect{}, false, fmt.Errorf("upgrade potion: multiple active effects overlap for mode %d", mode)
		}
		found = true
		result = UpgradePotionEffect{Mode: mode, Item: item, Group: group, Bonus: bonus, DurationMs: dur, UntilMs: until}
	}
	if err := rows.Err(); err != nil {
		return UpgradePotionEffect{}, false, err
	}
	return result, found, nil
}

// ActiveUpgradePotion returns the single active effect for mode at nowMs, if
// any. Expired effect rows are ignored; malformed or overlapping rows fail
// closed (Cn110UpgradePotionStore.ReadUpgradePotion).
func (s *Store) ActiveUpgradePotion(ctx context.Context, role int64, mode byte, nowMs int64) (UpgradePotionEffect, bool, error) {
	if s == nil || s.db == nil {
		return UpgradePotionEffect{}, false, fmt.Errorf("upgrade potion: store unavailable")
	}
	if role <= 0 || nowMs <= 0 {
		return UpgradePotionEffect{}, false, fmt.Errorf("upgrade potion: invalid query identity")
	}
	return readActiveUpgradePotion(ctx, s.db, role, mode, nowMs)
}

// UpgradePotionEffects returns active effects in notification order (usual
// mode 0 first, then amplify mode 1).
func (s *Store) UpgradePotionEffects(ctx context.Context, role int64, nowMs int64) ([]UpgradePotionEffect, error) {
	out := make([]UpgradePotionEffect, 0, 2)
	for _, mode := range []byte{0, 1} {
		eff, ok, err := s.ActiveUpgradePotion(ctx, role, mode, nowMs)
		if err != nil {
			return nil, err
		}
		if ok {
			out = append(out, eff)
		}
	}
	return out, nil
}

// UseUpgradePotion atomically checks cooldowns, consumes one potion from the
// stackable slot, activates the effect key and arms the group cooldown key.
func (s *Store) UseUpgradePotion(ctx context.Context, u UpgradePotionUse) (Item, error) {
	if s == nil || s.db == nil {
		return Item{}, fmt.Errorf("upgrade potion: store unavailable")
	}
	if u.Role <= 0 || u.Slot == 0 || u.Slot > 0x7fff || u.Template == 0 || u.Mode > 1 || u.Group < 0 || u.Bonus < 1 || u.Bonus > 100000 || u.DurationMs < 1 || u.NowMs <= 0 {
		return Item{}, fmt.Errorf("upgrade potion: invalid use request")
	}
	tx, err := s.db.BeginTx(ctx, nil)
	if err != nil {
		return Item{}, err
	}
	defer tx.Rollback()
	var exists int
	if err := tx.QueryRowContext(ctx, `SELECT 1 FROM characters WHERE id=?`, u.Role).Scan(&exists); err == sql.ErrNoRows {
		return Item{}, fmt.Errorf("upgrade potion: character %d not found", u.Role)
	} else if err != nil {
		return Item{}, err
	}
	var template uint32
	var quantity uint32
	err = tx.QueryRowContext(ctx, `SELECT template,quantity FROM stackable_items WHERE character_id=? AND slot=?`, u.Role, int(u.Slot)).Scan(&template, &quantity)
	if err == sql.ErrNoRows {
		return Item{}, fmt.Errorf("upgrade potion: stackable slot %d missing", u.Slot)
	}
	if err != nil {
		return Item{}, err
	}
	if template != u.Template || quantity == 0 {
		return Item{}, fmt.Errorf("upgrade potion: stackable slot %d mismatch", u.Slot)
	}
	if _, active, err := readActiveUpgradePotion(ctx, tx, u.Role, u.Mode, u.NowMs); err != nil {
		return Item{}, err
	} else if active {
		return Item{}, fmt.Errorf("upgrade potion: effect already active for mode %d", u.Mode)
	}
	groupKey := fmt.Sprintf("group:%d", u.Group)
	var groupUntil int64
	err = tx.QueryRowContext(ctx, `SELECT until_ms FROM character_item_cooldown WHERE character_id=? AND cooldown_key=?`, u.Role, groupKey).Scan(&groupUntil)
	if err == nil {
		if groupUntil > u.NowMs {
			return Item{}, fmt.Errorf("upgrade potion: item cooldown active for group %d (%d ms remaining)", u.Group, groupUntil-u.NowMs)
		}
		if _, err := tx.ExecContext(ctx, `DELETE FROM character_item_cooldown WHERE character_id=? AND cooldown_key=? AND until_ms=?`, u.Role, groupKey, groupUntil); err != nil {
			return Item{}, err
		}
	} else if err != sql.ErrNoRows {
		return Item{}, err
	}
	// Expired effect rows for the same mode are replaced by the new activation.
	if _, err := tx.ExecContext(ctx, `DELETE FROM character_item_cooldown WHERE character_id=? AND cooldown_key GLOB ? AND until_ms<=?`, u.Role, fmt.Sprintf("upgrade-potion:%d:*", u.Mode), u.NowMs); err != nil {
		return Item{}, err
	}
	if quantity == 1 {
		res, err := tx.ExecContext(ctx, `DELETE FROM stackable_items WHERE character_id=? AND slot=? AND template=? AND quantity=?`, u.Role, int(u.Slot), u.Template, quantity)
		if err != nil {
			return Item{}, err
		}
		if n, err := res.RowsAffected(); err != nil || n != 1 {
			if err != nil {
				return Item{}, err
			}
			return Item{}, fmt.Errorf("upgrade potion: stackable slot %d changed", u.Slot)
		}
	} else {
		res, err := tx.ExecContext(ctx, `UPDATE stackable_items SET quantity=? WHERE character_id=? AND slot=? AND template=? AND quantity=?`, quantity-1, u.Role, int(u.Slot), u.Template, quantity)
		if err != nil {
			return Item{}, err
		}
		if n, err := res.RowsAffected(); err != nil || n != 1 {
			if err != nil {
				return Item{}, err
			}
			return Item{}, fmt.Errorf("upgrade potion: stackable slot %d changed", u.Slot)
		}
	}
	until := u.NowMs + int64(u.DurationMs)
	effectKey := UpgradePotionCooldownKey(u.Mode, u.Template, u.Group, u.Bonus, u.DurationMs)
	for _, row := range []struct {
		key   string
		until int64
	}{{effectKey, until}, {groupKey, until}} {
		if _, err := tx.ExecContext(ctx, `INSERT INTO character_item_cooldown(character_id,cooldown_key,until_ms) VALUES(?,?,?)
			ON CONFLICT(character_id,cooldown_key) DO UPDATE SET until_ms=excluded.until_ms`, u.Role, row.key, row.until); err != nil {
			return Item{}, err
		}
	}
	if err := tx.Commit(); err != nil {
		return Item{}, err
	}
	return Item{Slot: u.Slot, Template: u.Template, Quantity: quantity - 1}, nil
}
