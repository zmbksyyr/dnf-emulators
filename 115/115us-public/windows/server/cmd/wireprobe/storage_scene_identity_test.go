package main

import (
	"context"
	"dfolan/internal/attendance"
	"dfolan/internal/database"
	"dfolan/internal/dungeon"
	"dfolan/internal/game/protocol"
	"dfolan/internal/honeytime"
	"dfolan/internal/workflow"
	"encoding/json"
	"path/filepath"
	"strings"
	"testing"
)

func storageSceneFixture(t *testing.T) (*database.Store, database.Character, uint16) {
	t.Helper()
	return storageSceneFixtureForJob(t, 0)
}

func storageSceneFixtureForJob(t *testing.T, profession byte) (*database.Store, database.Character, uint16) {
	t.Helper()
	ctx := context.Background()
	s, err := database.Open(ctx, database.Config{Driver: database.DriverSQLite, SQLitePath: filepath.Join(t.TempDir(), "scene.sqlite3"), MaxConnections: 1})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { s.Close() })
	if err = s.Migrate(ctx); err != nil {
		t.Fatal(err)
	}
	a, err := s.DevelopmentAccount(ctx, "scene-reload")
	if err != nil {
		t.Fatal(err)
	}
	state, err := honeytime.WriteState(json.RawMessage(`{"level":115,"future":{"keep":true}}`), honeytime.State{Version: 1, EventID: honeytime.EventID, CycleStart: 100, Day: 42, Seconds: 601})
	if err != nil {
		t.Fatal(err)
	}
	r, err := s.CreateCharacter(ctx, database.Character{AccountID: a, Name: "SceneRole", Profession: profession, ConfigVersion: strings.Repeat("a", 64), Request: []byte{0, 255}, State: state}, 24)
	if err != nil {
		t.Fatal(err)
	}
	persisted := r.WireID
	r.WireID = 30000
	return s, r, persisted
}

func checkStorageSceneIdentity(t *testing.T, s *database.Store, role database.Character, persisted uint16) {
	t.Helper()
	if role.WireID != 30000 {
		t.Fatalf("scene ID replaced: %d", role.WireID)
	}
	rows, err := s.Characters(context.Background(), role.AccountID)
	if err != nil || len(rows) != 1 || rows[0].WireID != persisted {
		t.Fatalf("stored roster identity changed: %v %v", rows, err)
	}
	var fields map[string]json.RawMessage
	if err = json.Unmarshal(role.State, &fields); err != nil || string(fields["future"]) != `{"keep":true}` {
		t.Fatal("unknown state lost")
	}
	run := &dungeon.Session{Loaded: true, Monsters: []protocol.DungeonMonster{{Entity: 4096}}, Dead: map[uint16]bool{}}
	if ok, e := run.ConfirmDeath(4096, persisted, role.WireID); ok || e == nil {
		t.Fatal("foreign killer accepted")
	}
	if ok, e := run.ConfirmDeath(4096, 30000, role.WireID); !ok || e != nil || !run.RoomCleared() {
		t.Fatalf("own kill failed after storage reload: %v", e)
	}
}

func TestRewardClaimsPreserveSceneIdentityOnCommitAndReplay(t *testing.T) {
	s, role, persisted := storageSceneFixture(t)
	ctx := context.Background()
	honey := &workflow.HoneyTimeService{Store: s, Catalog: &honeytime.Catalog{Daily: []honeytime.Tier{{Index: 0, DurationMillis: 600000, Reward: honeytime.Reward{Template: 100, Count: 1}}}}}
	signin := &workflow.NativeAttendanceService{Store: s, Catalog: &attendance.Catalog{Days: []attendance.Day{{Index: 0, Rewards: []attendance.Reward{{Template: 101, Count: 1}}}}}}
	var honeyMail, signinMail int64
	for i := 0; i < 2; i++ {
		next, receipt, applied, err := honey.Claim(ctx, role, workflow.TrackDaily, 0, 42, 100, "Reward", "Honey")
		if err != nil || applied != (i == 0) {
			t.Fatalf("honey claim %d: applied=%v err=%v", i, applied, err)
		}
		checkStorageSceneIdentity(t, s, next, persisted)
		if i == 0 {
			honeyMail = receipt.MailID
		} else if honeyMail != receipt.MailID {
			t.Fatal("honey replay duplicated mail")
		}
		role = next
		next2, receipt2, applied2, err := signin.Claim(ctx, role, 0, 42, 100, "Reward", "Attendance")
		if err != nil || applied2 != (i == 0) {
			t.Fatalf("attendance claim %d: applied=%v err=%v", i, applied2, err)
		}
		checkStorageSceneIdentity(t, s, next2, persisted)
		if i == 0 {
			signinMail = receipt2.MailID
		} else if signinMail != receipt2.MailID {
			t.Fatal("attendance replay duplicated mail")
		}
		role = next2
	}
}

// Hide the optional premium transaction to cover the fallback store contract.
type sceneEventOnlyStore struct{ boosterEventStore }

func TestBoosterCommitPreservesSceneIdentityOnBothStoragePaths(t *testing.T) {
	for _, atomic := range []bool{false, true} {
		s, role, persisted := storageSceneFixture(t)
		var store boosterEventStore = s
		if !atomic {
			store = sceneEventOnlyStore{s}
		}
		calls := 0
		for i := 0; i < 2; i++ {
			next, applied, err := commitBoosterEvent(context.Background(), store, role, "scene-reward", "scene-model", func(_ *database.Tx, current database.Character) (json.RawMessage, json.RawMessage, error) {
				calls++
				return current.State, json.RawMessage(`{}`), nil
			})
			if err != nil || applied != (i == 0) {
				t.Fatalf("atomic=%v iteration=%d: %v", atomic, i, err)
			}
			checkStorageSceneIdentity(t, s, next, persisted)
			role = next
		}
		if calls != 1 {
			t.Fatal("replayed booster applied twice")
		}
	}
}

func TestClosetSelectionPreservesSceneIdentity(t *testing.T) {
	s, role, persisted := storageSceneFixture(t)
	w := &worldSession{store: s, account: role.AccountID, role: role}
	c := &gameConnection{gatewayRuntime: &gatewayRuntime{gameStore: s}, worldState: w}
	c.event = func(map[string]any) {}
	for _, selected := range []byte{1, 2} {
		c.persistAvatarClosetSelected(selected)
		checkStorageSceneIdentity(t, s, w.role, persisted)
		got, _, err := readAvatarClosetSelected(w.role.State)
		if err != nil || got != selected {
			t.Fatalf("closet selection not committed: %d %v", got, err)
		}
	}
}
