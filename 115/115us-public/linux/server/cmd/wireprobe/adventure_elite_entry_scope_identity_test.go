package main

import (
	"dfolan/internal/adventureelite"
	"dfolan/internal/database"
	"dfolan/internal/dungeon"
	"testing"
)

func TestEntryScopedCombatDoesNotRequireTownRoster(t *testing.T) {
	t.Setenv(adventureelite.EnvKey, "0")
	w := &worldSession{role: database.Character{ID: 7, WireID: 30000}, channelType: 22, adventureEliteEntryProbeUsed: true,
		activeDungeon: &dungeon.Session{Loaded: true}, adventureElitePrepared: &adventureElitePreparation{EntryScoped: true, Owner: 7, Channel: 22, Selected: [3]int64{8}}}
	for _, op := range []uint16{39, 43, 45, 46, 69, 70, 71, 72, 117, 2015} {
		if err := w.eliteEntryProbeRequest(op); err != nil {
			t.Fatalf("valid admitted combat %d: %v", op, err)
		}
	}
	for _, mutate := range []func(){
		func() { w.adventureElitePrepared.Owner = 9 },
		func() { w.activeDungeon.Loaded = false },
		func() { w.activeDungeon.RaidManaged = true },
		func() { w.adventureElitePrepared.Settings[0] = 1 },
		func() { w.specialWarpPending = true },
	} {
		mutate()
		if err := w.eliteEntryProbeRequest(39); err == nil {
			t.Fatal("invalid preparation accepted")
		}
		w.adventureElitePrepared.Owner = 7
		w.activeDungeon.Loaded = true
		w.activeDungeon.RaidManaged = false
		w.adventureElitePrepared.Settings = [32]byte{}
		w.specialWarpPending = false
	}
	if err := w.eliteEntryProbeRequest(2062); err == nil {
		t.Fatal("ordinary run bypassed Odyssey direct-move gate")
	}
}
