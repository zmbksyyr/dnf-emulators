package main

import (
	"context"
	"dfolan/internal/character"
	"dfolan/internal/database"
	"dfolan/internal/dungeon"
	"dfolan/internal/game/protocol"
	"dfolan/internal/honeytime"
	"encoding/binary"
	"encoding/json"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

// Exercise real SQLite reloads with different persisted and online IDs. An
// allocator-only test cannot detect a timer replacing the selected identity.
func TestHoneyTimeSQLitePreservesSceneIdentity(t *testing.T) {
	ctx := context.Background()
	store, err := database.Open(ctx, database.Config{Driver: database.DriverSQLite, SQLitePath: filepath.Join(t.TempDir(), "identity.sqlite3"), MaxConnections: 1})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { store.Close() })
	if err = store.Migrate(ctx); err != nil {
		t.Fatal(err)
	}
	account, err := store.DevelopmentAccount(ctx, "honey-identity")
	if err != nil {
		t.Fatal(err)
	}
	role, err := store.CreateCharacter(ctx, database.Character{AccountID: account, Name: "Identity", Profession: 0, ConfigVersion: strings.Repeat("a", 64), Request: []byte{0, 255}, State: json.RawMessage(`{"level":115,"experience":12345,"future_field":{"keep":true}}`)}, 24)
	if err != nil {
		t.Fatal(err)
	}
	persistedID := role.WireID
	const onlineID uint16 = 30000
	if persistedID == onlineID {
		t.Fatal("fixture must use distinct identities")
	}
	role.WireID = onlineID
	w := &worldSession{store: store, account: account, role: role, level: 115, peer: &lanPeer{roleID: role.ID, actorID: onlineID}, state: database.WorldState{Position: database.WorldPosition{Town: 222, X: 200, Y: 200}}}
	now := time.Date(2026, 10, 22, 0, 0, 0, 0, time.UTC)
	verify := func(wantSeconds uint32) {
		t.Helper()
		if w.role.WireID != onlineID || w.peer.actorID != onlineID {
			t.Fatalf("scene identity changed: role=%d peer=%d", w.role.WireID, w.peer.actorID)
		}
		rows, e := store.Characters(ctx, account)
		if e != nil || len(rows) != 1 {
			t.Fatalf("read persisted role: %v rows=%d", e, len(rows))
		}
		if rows[0].WireID != persistedID {
			t.Fatalf("online identity leaked into database: %d", rows[0].WireID)
		}
		st, e := honeytime.ReadState(rows[0].State)
		if e != nil || st.Seconds != wantSeconds {
			t.Fatalf("online time not saved: %+v %v", st, e)
		}
		var fields map[string]json.RawMessage
		if e = json.Unmarshal(rows[0].State, &fields); e != nil || string(fields["future_field"]) != `{"keep":true}` {
			t.Fatalf("unrelated state lost: %s %v", rows[0].State, e)
		}
		xp, e := character.ExperiencePayload(w.role)
		if e != nil || xp[0] != 115 {
			t.Fatalf("saved level changed: %x %v", xp, e)
		}
		own, e := w.userAreaPayload()
		if e != nil {
			t.Fatal(e)
		}
		area, e := areaUsersPayload(222, 0, []*lanPeer{w.peer})
		if e != nil {
			t.Fatal(e)
		}
		if binary.LittleEndian.Uint16(own) != binary.LittleEndian.Uint16(area[10:]) {
			t.Fatal("own placement and area roster disagree")
		}
		run := &dungeon.Session{Loaded: true, Monsters: []protocol.DungeonMonster{{Entity: 4096}}, Dead: map[uint16]bool{}}
		if ok, e := run.ConfirmDeath(4096, persistedID, w.role.WireID); e == nil || ok {
			t.Fatal("foreign killer must still be rejected")
		}
		if ok, e := run.ConfirmDeath(4096, onlineID, w.role.WireID); e != nil || !ok || !run.RoomCleared() {
			t.Fatalf("own kill must clear room: confirmed=%v err=%v", ok, e)
		}
	}
	if _, _, err = w.honeyTimeRestore(ctx, now); err != nil {
		t.Fatal(err)
	}
	verify(0)
	for i := 1; i <= 2; i++ {
		if _, err = w.honeyTimeTick(ctx, now.Add(time.Duration(i)*30*time.Second), nil); err != nil {
			t.Fatal(err)
		}
		verify(uint32(i * 30))
	}
	// A reconnect/another day can run normalization again without changing ID.
	if _, _, err = w.honeyTimeRestore(ctx, now.Add(24*time.Hour)); err != nil {
		t.Fatal(err)
	}
	verify(0)
}
