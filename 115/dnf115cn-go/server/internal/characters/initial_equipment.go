package characters

import (
	"context"
	"database/sql"
	"dnflocal/internal/catalog"
	"fmt"
)

// The body-slot numbering follows the x64 reference item-space ABI and is
// separate from PVF item IDs. Live wear validation remains an acceptance gate.
var BodySlots = map[string]uint16{"[weapon]": 12, "[coat]": 14, "[shoulder]": 15, "[pants]": 16, "[shoes]": 17, "[waist]": 18, "[amulet]": 19, "[wrist]": 20, "[ring]": 21}

func (s *Store) EnsureInitialEquipment(ctx context.Context, r Role, c catalog.Starter, g catalog.Gameplay) error {
	p, e := c.Profession(r.Profession)
	if e != nil {
		return e
	}
	preset, e := p.CreationPreset(r.Options, r.Level)
	if e != nil {
		return e
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return e
	}
	defer tx.Rollback()
	if _, e = tx.ExecContext(ctx, `CREATE TABLE IF NOT EXISTS initial_equipment_seed_state(character_id INTEGER PRIMARY KEY,source TEXT NOT NULL)`); e != nil {
		return e
	}
	seeded := false
	var seededSource string
	e = tx.QueryRowContext(ctx, "SELECT source FROM initial_equipment_seed_state WHERE character_id=?", r.ID).Scan(&seededSource)
	if e == nil {
		if seededSource != c.Source.Checksum {
			return fmt.Errorf("initial equipment seed source mismatch")
		}
		seeded = true
	} else if e != nil && e != sql.ErrNoRows {
		return e
	}
	if !seeded {
		// Existing roles may have moved, replaced or disassembled every starter
		// instance before this seed ledger was introduced. Any retained initial
		// origin, progressed level or tutorial state proves the original grant
		// phase already ran; backfill the ledger without recreating equipment.
		var initialRows, tutorialRows int
		if e = tx.QueryRowContext(ctx, "SELECT count(*) FROM items WHERE character_id=? AND origin LIKE ?", r.ID, fmt.Sprintf("initial:%d:%%", r.ID)).Scan(&initialRows); e != nil {
			return e
		}
		if e = tx.QueryRowContext(ctx, "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='tutorial_progress'").Scan(&tutorialRows); e != nil {
			return e
		}
		if tutorialRows != 0 {
			if e = tx.QueryRowContext(ctx, "SELECT count(*) FROM tutorial_progress WHERE character_id=?", r.ID).Scan(&tutorialRows); e != nil {
				return e
			}
		}
		seeded = initialRows > 0 || tutorialRows > 0 || r.Level > 1
	}
	for category, id := range preset.Equipment {
		if id == 0 {
			continue
		}
		slot, ok := BodySlots[category]
		if !ok {
			return fmt.Errorf("unsupported initial equipment category %s", category)
		}
		item, ok := g.Items[id]
		if !ok || item.Kind != category || item.MinimumLevel > int32(r.Level) {
			return fmt.Errorf("initial equipment source mismatch: %d", id)
		}
		origin := fmt.Sprintf("initial:%d:%s", r.ID, category)
		var count int
		if e = tx.QueryRowContext(ctx, "SELECT count(*) FROM items WHERE origin=?", origin).Scan(&count); e != nil {
			return e
		}
		if count != 0 {
			var old uint32
			if e = tx.QueryRowContext(ctx, "SELECT template FROM items WHERE origin=? AND character_id=?", origin, r.ID).Scan(&old); e != nil {
				return e
			}
			// Correct only an original starter instance whose old template is in
			// this profession/category's PVF matrix. Player-acquired gear and its
			// slot are not touched.
			known := false
			for _, sourceID := range p.EquipmentColumns[category] {
				known = known || old == sourceID
			}
			if old != id && known {
				if _, e = tx.ExecContext(ctx, "UPDATE items SET template=?,durability=? WHERE origin=? AND character_id=? AND template=?", id, item.Durability, origin, r.ID, old); e != nil {
					return e
				}
			}
			continue
		}
		if seeded {
			continue
		}
		if e = tx.QueryRowContext(ctx, "SELECT count(*) FROM items WHERE character_id=? AND space=3 AND slot=?", r.ID, slot).Scan(&count); e != nil {
			return e
		}
		if count != 0 {
			return fmt.Errorf("initial equipment slot already occupied")
		}
		if _, e = tx.ExecContext(ctx, "INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(?,3,?,?,?,?)", r.ID, slot, id, item.Durability, origin); e != nil {
			return e
		}
	}
	if _, e = tx.ExecContext(ctx, "INSERT OR IGNORE INTO initial_equipment_seed_state VALUES(?,?)", r.ID, c.Source.Checksum); e != nil {
		return e
	}
	return tx.Commit()
}
