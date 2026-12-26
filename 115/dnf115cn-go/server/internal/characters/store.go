package characters

import (
	"context"
	"database/sql"
	"encoding/json"
	"fmt"
	_ "modernc.org/sqlite"
	"os"
	"path/filepath"
	"strings"
	"time"
	"unicode"
	"unicode/utf8"
)

type Role struct {
	ID         int64
	Slot       uint16
	Name       string
	Profession byte
	Growth     byte
	// Mode is the per-character client mode, derived from the create dialog's
	// recorded options so the persisted roster keeps the client's own answer.
	// It is not stored separately: options is already the authoritative
	// record, and the user's existing save must not be migrated for it.
	Mode          byte
	Options       []byte
	Level         byte
	CreatedAt     string
	Fatigue       uint16
	FatigueUsed   uint16
	BonusFatigue  uint16
	StandSlot     byte
	Worn          []Item
	TutorialFlags []byte
}
type Policy struct {
	DailyFatigueReset   *FatigueResetPolicy `json:"daily_fatigue_reset,omitempty"`
	InitialFatigue      uint16              `json:"initial_fatigue"`
	InitialBonusFatigue uint16              `json:"initial_bonus_fatigue"`
	InitialVaultSlots   uint16              `json:"initial_vault_slots"`
}
type Store struct {
	db         *sql.DB
	policy     Policy
	legacyCera bool
}

func LoadPolicy(path string) (Policy, error) {
	var p Policy
	b, e := os.ReadFile(path)
	if e != nil {
		return p, e
	}
	e = json.Unmarshal(b, &p)
	if e != nil {
		return p, e
	}
	if p.InitialFatigue > 32767 || p.InitialBonusFatigue > 32767 {
		return p, fmt.Errorf("fatigue outside native range")
	}
	if p.InitialVaultSlots > 0x100 {
		return p, fmt.Errorf("vault capacity outside native range")
	}
	return p, nil
}

func Open(path string, policies ...Policy) (*Store, error) {
	var policy Policy
	if len(policies) > 0 {
		policy = policies[0]
	}
	if e := os.MkdirAll(filepath.Dir(path), 0755); e != nil {
		return nil, e
	}
	db, e := sql.Open("sqlite", path)
	if e != nil {
		return nil, e
	}
	db.SetMaxOpenConns(1)
	for _, q := range []string{"PRAGMA journal_mode=WAL", "PRAGMA synchronous=FULL", "PRAGMA busy_timeout=5000", `CREATE TABLE IF NOT EXISTS characters(id INTEGER PRIMARY KEY AUTOINCREMENT,account TEXT NOT NULL,slot INTEGER NOT NULL,name TEXT NOT NULL,name_key TEXT NOT NULL UNIQUE,profession INTEGER NOT NULL,options BLOB NOT NULL,level INTEGER NOT NULL DEFAULT 1,created_at TEXT NOT NULL,source_sha256 TEXT NOT NULL,UNIQUE(account,slot))`} {
		if _, e = db.Exec(q); e != nil {
			db.Close()
			return nil, e
		}
	}
	rows, e := db.Query("PRAGMA table_info(characters)")
	if e != nil {
		db.Close()
		return nil, e
	}
	hasFatigue := false
	hasFatigueUsed := false
	for rows.Next() {
		var id, notnull, pk int
		var name, typ string
		var def sql.NullString
		if e = rows.Scan(&id, &name, &typ, &notnull, &def, &pk); e != nil {
			rows.Close()
			db.Close()
			return nil, e
		}
		if name == "fatigue" {
			hasFatigue = true
		}
		if name == "fatigue_used" {
			hasFatigueUsed = true
		}
	}
	e = rows.Err()
	rows.Close()
	if e != nil {
		db.Close()
		return nil, e
	}
	if !hasFatigue {
		tx, e := db.Begin()
		if e != nil {
			db.Close()
			return nil, e
		}
		for _, q := range []string{"ALTER TABLE characters ADD COLUMN fatigue INTEGER NOT NULL DEFAULT 0", "ALTER TABLE characters ADD COLUMN bonus_fatigue INTEGER NOT NULL DEFAULT 0"} {
			if _, e = tx.Exec(q); e != nil {
				tx.Rollback()
				db.Close()
				return nil, e
			}
		}
		if _, e = tx.Exec("UPDATE characters SET fatigue=?,bonus_fatigue=?", policy.InitialFatigue, policy.InitialBonusFatigue); e != nil {
			tx.Rollback()
			db.Close()
			return nil, e
		}
		if _, e = tx.Exec("PRAGMA user_version=2"); e != nil {
			tx.Rollback()
			db.Close()
			return nil, e
		}
		if e = tx.Commit(); e != nil {
			db.Close()
			return nil, e
		}
	}
	if !hasFatigueUsed {
		if _, e = db.Exec("ALTER TABLE characters ADD COLUMN fatigue_used INTEGER NOT NULL DEFAULT 0"); e != nil {
			db.Close()
			return nil, e
		}
		if _, e = db.Exec("PRAGMA user_version=3"); e != nil {
			db.Close()
			return nil, e
		}
	}
	return &Store{db: db, policy: policy}, nil
}
func (s *Store) Close() error { return s.db.Close() }
func ValidName(name string) bool {
	if _, e := EncodeName(name); e != nil || !utf8.ValidString(name) || strings.TrimSpace(name) != name {
		return false
	}
	for _, r := range name {
		if unicode.IsControl(r) {
			return false
		}
	}
	return true
}
func (s *Store) Available(ctx context.Context, name string) (bool, error) {
	if !ValidName(name) {
		return false, nil
	}
	var n int
	e := s.db.QueryRowContext(ctx, "SELECT count(*) FROM characters WHERE name_key=?", strings.ToLower(name)).Scan(&n)
	return n == 0, e
}
func (s *Store) List(ctx context.Context) ([]Role, error) {
	if e := s.RefreshDailyFatigue(ctx, time.Now()); e != nil {
		return nil, e
	}
	if _, e := s.db.ExecContext(ctx, "CREATE TABLE IF NOT EXISTS character_roster_layout_v38(character_id INTEGER PRIMARY KEY,stand_slot INTEGER NOT NULL DEFAULT 0)"); e != nil {
		return nil, e
	}
	rows, e := s.db.QueryContext(ctx, "SELECT c.id,c.slot,c.name,c.profession,c.options,c.level,c.created_at,c.fatigue,c.fatigue_used,c.bonus_fatigue,coalesce(o.stand_slot,0) FROM characters c LEFT JOIN character_roster_layout_v38 o ON o.character_id=c.id WHERE c.account=? ORDER BY c.slot", "local-stage1")
	if e != nil {
		return nil, e
	}
	defer rows.Close()
	var out []Role
	for rows.Next() {
		var r Role
		if e = rows.Scan(&r.ID, &r.Slot, &r.Name, &r.Profession, &r.Options, &r.Level, &r.CreatedAt, &r.Fatigue, &r.FatigueUsed, &r.BonusFatigue, &r.StandSlot); e != nil {
			return nil, e
		}
		r.Growth = CreationGrowth(r.Options)
		r.Mode = CharacterMode(r.Options)
		out = append(out, r)
	}
	return out, rows.Err()
}
func (s *Store) Create(ctx context.Context, name string, profession byte, options []byte) (Role, error) {
	var r Role
	if !ValidName(name) || profession > 17 || len(options) < 10 || len(options) > 16 {
		return r, fmt.Errorf("unsupported character request")
	}
	tx, e := s.db.BeginTx(ctx, nil)
	if e != nil {
		return r, e
	}
	defer tx.Rollback()
	var count int
	var slot int
	if e = tx.QueryRowContext(ctx, "SELECT count(*) FROM characters WHERE account=?", "local-stage1").Scan(&count); e != nil {
		return r, e
	}
	for slot = 0; slot < CurrentClientCharacterSlots; slot++ {
		var occupied int
		if e = tx.QueryRowContext(ctx, "SELECT count(*) FROM characters WHERE account=? AND slot=?", "local-stage1", slot).Scan(&occupied); e != nil {
			return r, e
		}
		if occupied == 0 {
			break
		}
	}
	if count >= CurrentClientCharacterSlots || slot >= CurrentClientCharacterSlots {
		return r, fmt.Errorf("local character slots full")
	}
	r = Role{Slot: uint16(slot), Name: name, Profession: profession, Options: append([]byte(nil), options...), Level: 1, CreatedAt: time.Now().UTC().Format(time.RFC3339Nano)}
	r.Fatigue = s.policy.InitialFatigue
	r.BonusFatigue = s.policy.InitialBonusFatigue
	result, e := tx.ExecContext(ctx, "INSERT INTO characters(account,slot,name,name_key,profession,options,level,created_at,source_sha256,fatigue,bonus_fatigue) VALUES(?,?,?,?,?,?,?,?,?,?,?)", "local-stage1", r.Slot, name, strings.ToLower(name), profession, options, 1, r.CreatedAt, "61e4123b36d8e8367a4e9600486e395d91b30629c66c76a04466bb8c1b187cbe", r.Fatigue, r.BonusFatigue)
	if e != nil {
		return Role{}, e
	}
	r.ID, e = result.LastInsertId()
	if e != nil {
		return Role{}, e
	}
	if e = tx.Commit(); e != nil {
		return Role{}, e
	}
	rows, e := s.List(ctx)
	if e != nil {
		return Role{}, e
	}
	rows, e = s.persistLayout(ctx, rows)
	if e != nil {
		return Role{}, e
	}
	for _, row := range rows {
		if row.ID == r.ID {
			return row, nil
		}
	}
	return r, nil
}
func (s *Store) Export(ctx context.Context, path string) error {
	rows, e := s.List(ctx)
	if e != nil {
		return e
	}
	b, e := json.MarshalIndent(rows, "", "  ")
	if e != nil {
		return e
	}
	return os.WriteFile(path, b, 0600)
}
