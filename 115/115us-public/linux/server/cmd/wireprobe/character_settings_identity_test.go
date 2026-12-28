package main

import (
	"context"
	"dfolan/internal/character"
	"dfolan/internal/database"
	"dfolan/internal/dungeon"
	"dfolan/internal/game/protocol"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"testing"
)

func TestCharacterSettingsPreserveSceneIdentityOnCommitAndReplay(t *testing.T) {
	ctx := context.Background()
	raw, err := hex.DecodeString("00067600052e006c000500080075007700007800007900007a00007b00000000")
	if err != nil {
		t.Fatal(err)
	}
	combo, err := protocol.DecodeComboSkillInfo(raw)
	if err != nil {
		t.Fatal(err)
	}
	for _, name := range []string{"buff", "preset", "commands", "combo", "combo-clear", "title-appearance"} {
		t.Run(name, func(t *testing.T) {
			s, role, persisted := storageSceneFixtureForJob(t, 9)
			cs := &character.Service{Store: s}
			apply := func(role database.Character, key string) (database.Character, bool, error) {
				switch name {
				case "buff":
					return cs.SaveBuffEnhancement(ctx, role, key, protocol.BuffEnhancementRequest{Kind: 48, List: 46, Slot: 65535})
				case "preset":
					return cs.SaveSkillPreset(ctx, role, key, protocol.SkillPreset{})
				case "commands":
					return cs.SaveSkillCommands(ctx, role, key, protocol.SkillCommands{Raw: []byte{0}})
				case "combo":
					return cs.SaveComboSkillInfo(ctx, role, key, combo)
				case "combo-clear":
					return cs.ClearComboSkillInfo(ctx, role, key)
				default:
					return cs.ApplyTitleAppearance(ctx, role, key, 0)
				}
			}
			if name == "combo-clear" {
				role, _, err = cs.SaveComboSkillInfo(ctx, role, "seed-combo", combo)
				if err != nil {
					t.Fatal(err)
				}
			}
			for i := 0; i < 2; i++ {
				next, applied, err := apply(role, "settings-identity-"+name)
				if err != nil || applied != (i == 0) {
					t.Fatalf("commit/replay %d: applied=%v err=%v", i, applied, err)
				}
				checkStorageSceneIdentity(t, s, next, persisted)
				var state character.State
				if err = json.Unmarshal(next.State, &state); err != nil {
					t.Fatal(err)
				}
				if name == "commands" && len(state.SkillCommands) != 1 || name == "preset" && len(state.SkillPreset) != protocol.SkillPresetConfigBytes || name == "combo" && len(state.ComboSkillInfo) == 0 || name == "combo-clear" && len(state.ComboSkillInfo) != 0 {
					t.Fatal("setting did not survive persistence")
				}
				role = next
			}
		})
	}
}

// Login sends BUFF registration automatically. Exercise the actual gateway save
// after repeated logins, with actor IDs deliberately different from the DB slot.
func TestBuffRegistrationAfterReconnectKeepsDungeonOwner(t *testing.T) {
	s, original, persisted := storageSceneFixture(t)
	cs := &character.Service{Store: s}
	for _, actor := range []uint16{7, 8, 30000} {
		t.Run(fmt.Sprint(actor), func(t *testing.T) {
			rows, err := s.Characters(context.Background(), original.AccountID)
			if err != nil || len(rows) != 1 || rows[0].WireID != persisted {
				t.Fatalf("roster changed: %v", err)
			}
			role := rows[0]
			role.WireID = actor
			w := &worldSession{store: s, account: role.AccountID, role: role}
			session := &buffEnhancementSession{}
			if _, err = session.save(cs, w, []byte{0, 0, 48, 46, 255, 255}); err != nil {
				t.Fatal(err)
			}
			if w.role.WireID != actor {
				t.Fatalf("BUFF registration changed actor %d to %d", actor, w.role.WireID)
			}
			run := &dungeon.Session{Loaded: true, Monsters: []protocol.DungeonMonster{{Entity: 4096}}, Dead: map[uint16]bool{}}
			if ok, e := run.ConfirmDeath(4096, persisted, w.role.WireID); ok || e == nil {
				t.Fatal("foreign killer accepted")
			}
			if ok, e := run.ConfirmDeath(4096, actor, w.role.WireID); !ok || e != nil || !run.RoomCleared() {
				t.Fatalf("room still blocked after BUFF save: %v", e)
			}
			rows, err = s.Characters(context.Background(), original.AccountID)
			if err != nil || len(rows) != 1 || rows[0].WireID != persisted {
				t.Fatalf("runtime actor leaked to DB: %v", err)
			}
		})
	}
}
