package database

import (
	"context"
	"database/sql"
	"encoding/json"
	"errors"
	"fmt"
	"path/filepath"
	"strings"
	"sync"
	"testing"
	"time"

	"dfolan/internal/catalog"
	"dfolan/internal/savecontract"
)

type guildFixture struct {
	store *Store
	db    *sql.DB
	path  string
	rules catalog.GuildRules
}

func newGuildFixture(t *testing.T) guildFixture {
	t.Helper()
	path := filepath.Join(t.TempDir(), "guild.sqlite3")
	db, err := openSQLite(context.Background(), path, 4, 5000)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { db.Close() })
	if err = migrateSQLiteAll(context.Background(), db); err != nil {
		t.Fatal(err)
	}
	e := newSQLiteEngine(db)
	return guildFixture{store: &Store{engine: e, queries: e.queries()}, db: db, path: path,
		rules: catalog.GuildRules{CreateGold: 37, SourceChecksum: strings.Repeat("a", 64), ScriptSHA256: strings.Repeat("b", 64)}}
}

func (f guildFixture) player(t *testing.T, id, account int64, gold uint32) GuildIdentity {
	t.Helper()
	if _, err := f.db.Exec(`INSERT INTO accounts(id,username) VALUES(?,?) ON CONFLICT(id) DO NOTHING`, account, fmt.Sprintf("account%d", account)); err != nil {
		t.Fatal(err)
	}
	state := []byte(fmt.Sprintf(`{"inventory":{"gold":%d,"future_bag":[1,2]},"future_role":{"precise":9007199254740993}}`, gold))
	if _, err := f.db.Exec(`INSERT INTO characters(id,account_id,wire_id,name,profession,create_request,config_version,state) VALUES(?,?,?,?,0,?,?,?)`,
		id, account, id, fmt.Sprintf("char%d", id), []byte{1}, savecontract.Identity(), state); err != nil {
		t.Fatal(err)
	}
	return GuildIdentity{AccountID: account, CharacterID: id, Session: fmt.Sprintf("session-%d", id)}
}

func (f guildFixture) request(t *testing.T, a, b GuildIdentity, name string) GuildCreationRequest {
	t.Helper()
	r, err := f.store.BeginGuildCreation(context.Background(), a, b, name, "简介", f.rules.SourceChecksum, time.Now().Add(time.Hour))
	if err != nil {
		t.Fatal(err)
	}
	return r
}

func (f guildFixture) approve(t *testing.T, r GuildCreationRequest) {
	t.Helper()
	if _, err := f.store.ResolveGuildCreation(context.Background(), r.Approver, r.Token, true); err != nil {
		t.Fatal(err)
	}
}

func (f guildFixture) gold(t *testing.T, id int64) uint32 {
	t.Helper()
	var gold uint32
	if err := f.db.QueryRow(`SELECT json_extract(state,'$.inventory.gold') FROM characters WHERE id=?`, id).Scan(&gold); err != nil {
		t.Fatal(err)
	}
	return gold
}

func TestGuildCreationAtomicReplayAndReopen(t *testing.T) {
	f := newGuildFixture(t)
	a, b := f.player(t, 1, 1, 100), f.player(t, 2, 2, 100)
	r := f.request(t, a, b, "公会一")
	if _, _, _, err := f.store.CommitGuildCreation(context.Background(), a, b, r.Token, f.rules); !errors.Is(err, ErrGuildApproval) {
		t.Fatalf("unapproved: %v", err)
	}
	f.approve(t, r)
	var wg sync.WaitGroup
	type result struct {
		id     int64
		replay bool
		err    error
	}
	results := make(chan result, 8)
	for range 8 {
		wg.Go(func() {
			g, _, replay, err := f.store.CommitGuildCreation(context.Background(), a, b, r.Token, f.rules)
			results <- result{g.ID, replay, err}
		})
	}
	wg.Wait()
	close(results)
	var id int64
	fresh := 0
	for v := range results {
		if v.err != nil {
			t.Fatal(v.err)
		}
		if !v.replay {
			fresh++
		}
		if id != 0 && id != v.id {
			t.Fatal("replay returned a different guild")
		}
		id = v.id
	}
	if fresh != 1 || f.gold(t, a.CharacterID) != 63 || f.gold(t, b.CharacterID) != 100 {
		t.Fatalf("fresh=%d; double charge or charged approver", fresh)
	}
	var unknown string
	if err := f.db.QueryRow(`SELECT json_extract(state,'$.future_role.precise') FROM characters WHERE id=1`).Scan(&unknown); err != nil || unknown != "9007199254740993" {
		t.Fatalf("unknown fields corrupted: %q %v", unknown, err)
	}
	// Reopen using a second independent handle, exercising the on-disk aggregate
	// and idempotent migrations rather than any connection/session cache.
	db, err := openSQLite(context.Background(), f.path, 1, 5000)
	if err != nil {
		t.Fatal(err)
	}
	defer db.Close()
	if err = migrateSQLiteAll(context.Background(), db); err != nil {
		t.Fatal(err)
	}
	e := newSQLiteEngine(db)
	s := &Store{engine: e, queries: e.queries()}
	g, m, err := s.LoadCharacterGuild(context.Background(), b.AccountID, b.CharacterID)
	if err != nil || g.ID != id || g.LeaderID != a.CharacterID || len(m) != 2 {
		t.Fatalf("restore: %+v %+v %v", g, m, err)
	}
	if _, _, err = s.LoadCharacterGuild(context.Background(), a.AccountID, b.CharacterID); err == nil {
		t.Fatal("cross-account read allowed")
	}
}

func TestGuildNameRaceAndInsufficientGold(t *testing.T) {
	f := newGuildFixture(t)
	a, b, c, d := f.player(t, 1, 1, 100), f.player(t, 2, 2, 100), f.player(t, 3, 3, 36), f.player(t, 4, 4, 100)
	r1, r2 := f.request(t, a, b, "同名公会"), f.request(t, c, d, "同名公会")
	f.approve(t, r1)
	f.approve(t, r2)
	if _, _, _, err := f.store.CommitGuildCreation(context.Background(), c, d, r2.Token, f.rules); !errors.Is(err, ErrGuildGold) {
		t.Fatalf("balance: %v", err)
	}
	if f.gold(t, 3) != 36 {
		t.Fatal("failed creation charged gold")
	}
	available, err := f.store.GuildNameAvailable(context.Background(), r2.Name)
	if err != nil || !available {
		t.Fatalf("failed creation retained guild: %v", err)
	}
	if _, _, _, err = f.store.CommitGuildCreation(context.Background(), a, b, r1.Token, f.rules); err != nil {
		t.Fatal(err)
	}
	if _, _, _, err = f.store.CommitGuildCreation(context.Background(), c, d, r2.Token, f.rules); !errors.Is(err, ErrGuildName) {
		t.Fatalf("name collision: %v", err)
	}
	if f.gold(t, 3) != 36 {
		t.Fatal("collision charged gold")
	}
}

func TestGuildApprovalIdentityCancellationAndExpiry(t *testing.T) {
	f := newGuildFixture(t)
	a, b, c := f.player(t, 1, 1, 100), f.player(t, 2, 2, 100), f.player(t, 3, 1, 100)
	ctx := context.Background()
	if _, err := f.store.BeginGuildCreation(ctx, a, c, "self", "", f.rules.SourceChecksum, time.Now().Add(time.Hour)); !errors.Is(err, ErrGuildIdentity) {
		t.Fatalf("same account: %v", err)
	}
	r := f.request(t, a, b, "审批公会")
	if _, err := f.store.ResolveGuildCreation(ctx, a, r.Token, true); !errors.Is(err, ErrGuildIdentity) {
		t.Fatalf("self approval: %v", err)
	}
	stale := b
	stale.Session = "new-session"
	if _, err := f.store.ResolveGuildCreation(ctx, stale, r.Token, true); !errors.Is(err, ErrGuildIdentity) {
		t.Fatalf("reconnect replay: %v", err)
	}
	if _, err := f.store.BeginGuildCreation(ctx, c, b, "other", "", f.rules.SourceChecksum, time.Now().Add(time.Hour)); !errors.Is(err, ErrGuildBusy) {
		t.Fatalf("overlapping approval: %v", err)
	}
	f.approve(t, r)
	if _, err := f.store.CancelGuildSession(ctx, stale); err != nil {
		t.Fatal(err)
	}
	saved, err := f.store.queries.GuildRequest(ctx, r.Token)
	if err != nil || saved.Status != "approved" {
		t.Fatalf("stale disconnect cancelled current request: %+v %v", saved, err)
	}
	if _, err = f.store.CancelGuildSession(ctx, b); err != nil {
		t.Fatal(err)
	}
	if _, _, _, err = f.store.CommitGuildCreation(ctx, a, b, r.Token, f.rules); !errors.Is(err, ErrGuildApproval) {
		t.Fatalf("cancelled approval: %v", err)
	}
	r = f.request(t, a, b, "审批公会")
	f.approve(t, r)
	now := time.Now().UnixMilli()
	if _, err = f.db.Exec(`UPDATE guild_creation_requests SET created_at=?,expires_at=? WHERE token=?`, now-2000, now-1000, r.Token); err != nil {
		t.Fatal(err)
	}
	if _, _, _, err = f.store.CommitGuildCreation(ctx, a, b, r.Token, f.rules); !errors.Is(err, ErrGuildApproval) {
		t.Fatalf("expired approval: %v", err)
	}
	r2 := f.request(t, a, b, "过期后重试")
	if r2.Token == r.Token {
		t.Fatal("token reused")
	}
	if _, err = f.store.ResolveGuildCreation(ctx, b, r2.Token, false); err != nil {
		t.Fatal(err)
	}
	if _, err = f.store.ResolveGuildCreation(ctx, b, r2.Token, true); !errors.Is(err, ErrGuildApproval) {
		t.Fatalf("rejected approval revived: %v", err)
	}
	f.request(t, a, b, "拒绝后重试")
}

func TestGuildCreateFailureRollsBackAllWrites(t *testing.T) {
	f := newGuildFixture(t)
	a, b := f.player(t, 1, 1, 100), f.player(t, 2, 2, 100)
	r := f.request(t, a, b, "原子事务")
	f.approve(t, r)
	if _, err := f.db.Exec(`CREATE TRIGGER guild_test_fail BEFORE UPDATE ON guild_creation_requests
 WHEN NEW.status='created' BEGIN SELECT RAISE(ABORT,'injected receipt failure'); END`); err != nil {
		t.Fatal(err)
	}
	if _, _, _, err := f.store.CommitGuildCreation(context.Background(), a, b, r.Token, f.rules); err == nil {
		t.Fatal("injected failure ignored")
	}
	for _, table := range []string{"guilds", "guild_members"} {
		var count int
		if err := f.db.QueryRow("SELECT count(*) FROM " + table).Scan(&count); err != nil || count != 0 {
			t.Fatalf("partial %s: %d %v", table, count, err)
		}
	}
	if f.gold(t, 1) != 100 {
		t.Fatal("transaction failure charged gold")
	}
	saved, err := f.store.queries.GuildRequest(context.Background(), r.Token)
	if err != nil || saved.Status != "approved" {
		t.Fatalf("approval lost: %+v %v", saved, err)
	}
	if _, err = f.db.Exec(`DROP TRIGGER guild_test_fail`); err != nil {
		t.Fatal(err)
	}
	if _, _, _, err = f.store.CommitGuildCreation(context.Background(), a, b, r.Token, f.rules); err != nil {
		t.Fatal(err)
	}
}

func TestGuildGoldRejectsMalformedStateAndPreservesUnknown(t *testing.T) {
	for _, raw := range []string{`null`, `{}`, `{"inventory":null}`, `{"inventory":{"gold":-1}}`, `{"inventory":{"gold":4294967296}}`, `{"inventory":{"gold":1.5}}`} {
		if _, err := debitGuildGold(json.RawMessage(raw), 1); err == nil {
			t.Fatalf("accepted %s", raw)
		}
	}
}

func TestGuildMigrationPreservesExistingCharacterAndLedger(t *testing.T) {
	ctx := context.Background()
	db, err := openSQLite(ctx, filepath.Join(t.TempDir(), "before-guild.sqlite3"), 1, 5000)
	if err != nil {
		t.Fatal(err)
	}
	defer db.Close()
	for _, name := range sqliteMigrationSections {
		if name == "0043_guild_foundation.sql" {
			continue
		}
		if err = migrateSQLite(ctx, db, name); err != nil {
			t.Fatal(err)
		}
	}
	f := guildFixture{db: db, rules: catalog.GuildRules{SourceChecksum: strings.Repeat("a", 64)}}
	f.player(t, 1, 1, 300000)
	var before, after []byte
	if err = db.QueryRow(`SELECT state FROM characters WHERE id=1`).Scan(&before); err != nil {
		t.Fatal(err)
	}
	var oldChecksum, newChecksum string
	if err = db.QueryRow(`SELECT checksum FROM storage_migrations WHERE name='0001_core.sql'`).Scan(&oldChecksum); err != nil {
		t.Fatal(err)
	}
	if err = migrateSQLiteAll(ctx, db); err != nil {
		t.Fatal(err)
	}
	if err = migrateSQLiteAll(ctx, db); err != nil {
		t.Fatal(err)
	}
	if err = db.QueryRow(`SELECT state FROM characters WHERE id=1`).Scan(&after); err != nil {
		t.Fatal(err)
	}
	if string(before) != string(after) {
		t.Fatal("additive guild migration rewrote old character")
	}
	if err = db.QueryRow(`SELECT checksum FROM storage_migrations WHERE name='0001_core.sql'`).Scan(&newChecksum); err != nil {
		t.Fatal(err)
	}
	if oldChecksum != newChecksum {
		t.Fatal("old migration checksum changed")
	}
	var count int
	if err = db.QueryRow(`SELECT count(*) FROM guilds`).Scan(&count); err != nil || count != 0 {
		t.Fatalf("migration created a guild: %d %v", count, err)
	}
}

func TestGuildSourceMismatchAndExactBalance(t *testing.T) {
	f := newGuildFixture(t)
	a, b := f.player(t, 1, 1, f.rules.CreateGold), f.player(t, 2, 2, 100)
	r := f.request(t, a, b, "余额边界")
	f.approve(t, r)
	changed := f.rules
	changed.SourceChecksum = strings.Repeat("c", 64)
	if _, _, _, err := f.store.CommitGuildCreation(context.Background(), a, b, r.Token, changed); err == nil {
		t.Fatal("source change accepted old approval")
	}
	if f.gold(t, 1) != f.rules.CreateGold {
		t.Fatal("source mismatch charged gold")
	}
	if _, _, _, err := f.store.CommitGuildCreation(context.Background(), a, b, r.Token, f.rules); err != nil {
		t.Fatal(err)
	}
	if f.gold(t, 1) != 0 {
		t.Fatal("exact balance did not pay exactly once")
	}
	c := f.player(t, 3, 3, 100)
	if _, err := f.store.BeginGuildCreation(context.Background(), a, c, "第二公会", "", f.rules.SourceChecksum, time.Now().Add(time.Hour)); !errors.Is(err, ErrGuildMember) {
		t.Fatalf("member joined second guild: %v", err)
	}
}

func TestGuildReconnectRecoveryIsOwnedAndSessionScoped(t *testing.T) {
	f := newGuildFixture(t)
	a, b, c, d := f.player(t, 1, 1, 100), f.player(t, 2, 2, 100), f.player(t, 3, 3, 100), f.player(t, 4, 4, 100)
	r1, r2 := f.request(t, a, b, "恢复一"), f.request(t, c, d, "恢复二")
	ctx := context.Background()
	f.approve(t, r1)
	if events, err := f.store.CancelOtherGuildSessions(ctx, a); err != nil || len(events) != 0 {
		t.Fatalf("current session cancelled: %+v %v", events, err)
	}
	forged := a
	forged.AccountID = c.AccountID
	forged.Session = "new"
	if _, err := f.store.CancelOtherGuildSessions(ctx, forged); err == nil {
		t.Fatal("cross-account recovery allowed")
	}
	current := a
	current.Session = "new"
	events, err := f.store.CancelOtherGuildSessions(ctx, current)
	if err != nil || len(events) != 1 || events[0].Token != r1.Token || events[0].Status != "cancelled" {
		t.Fatalf("recovery: %+v %v", events, err)
	}
	other, err := f.store.queries.GuildRequest(ctx, r2.Token)
	if err != nil || other.Status != "pending" {
		t.Fatalf("unrelated request changed: %+v %v", other, err)
	}
	if _, _, _, err = f.store.CommitGuildCreation(ctx, a, b, r1.Token, f.rules); !errors.Is(err, ErrGuildApproval) {
		t.Fatalf("pre-reconnect approval reused: %v", err)
	}
	if _, err = f.store.BeginGuildCreation(ctx, current, b, "恢复一", "", f.rules.SourceChecksum, time.Now().Add(time.Hour)); err != nil {
		t.Fatal(err)
	}
}

func TestGuildBothParticipantsRequireTheSaveContract(t *testing.T) {
	for _, phase := range []string{"begin", "resolve", "commit"} {
		for _, actorID := range []int64{1, 2} {
			t.Run(fmt.Sprintf("%s/character-%d", phase, actorID), func(t *testing.T) {
				f := newGuildFixture(t)
				a, b := f.player(t, 1, 1, 100), f.player(t, 2, 2, 100)
				ctx := context.Background()
				var r GuildCreationRequest
				if phase != "begin" {
					r = f.request(t, a, b, "源一致性")
				}
				if phase == "commit" {
					f.approve(t, r)
				}
				if _, err := f.db.Exec(`UPDATE characters SET config_version=? WHERE id=?`, strings.Repeat("c", 64), actorID); err != nil {
					t.Fatal(err)
				}
				var err error
				switch phase {
				case "begin":
					_, err = f.store.BeginGuildCreation(ctx, a, b, "源一致性", "", f.rules.SourceChecksum, time.Now().Add(time.Hour))
				case "resolve":
					_, err = f.store.ResolveGuildCreation(ctx, b, r.Token, true)
				case "commit":
					_, _, _, err = f.store.CommitGuildCreation(ctx, a, b, r.Token, f.rules)
				}
				if err == nil {
					t.Fatal("mixed source participants accepted")
				}
				if f.gold(t, 1) != 100 {
					t.Fatal("source mismatch charged founder")
				}
				var count int
				if err = f.db.QueryRow(`SELECT count(*) FROM guilds`).Scan(&count); err != nil || count != 0 {
					t.Fatalf("guild created despite source mismatch: %d %v", count, err)
				}
			})
		}
	}
}
