package main

import (
	"context"
	"dfolan/internal/adventureelite"
	"dfolan/internal/catalog"
	"dfolan/internal/dungeon"
	"dfolan/internal/game/protocol"
	"testing"
)

func TestAllDungeonElitePreparationEndsBeforeReselection(t *testing.T) {
	t.Setenv("DFO_ELITE_COMPANION_PILOT", "all")
	w, _ := allEliteWorld(t)
	t.Setenv(adventureelite.EnvKey, "0")
	w.channelType = 22
	w.role.WireID = 30000
	s := &dungeon.Session{Definition: catalog.DungeonDefinition{ID: 17, Script: catalog.ScriptRecord{Path: "contents/reentry.dgn"}}}
	r := protocol.DungeonSelection{ID: 17, Party: 65535}
	for attempt := 0; attempt < 2; attempt++ {
		w.selectingDungeon = true
		if err := w.validateEliteEntryProbe(r); err != nil {
			t.Fatalf("selection %d blocked by previous run: %v", attempt, err)
		}
		packets, err := w.allDungeonEliteEntryPackets(context.Background(), r, s)
		if err != nil || len(packets) == 0 {
			t.Fatalf("entry %d: packets=%d err=%v", attempt, len(packets), err)
		}
		if w.adventureElitePrepared == nil || !w.adventureElitePrepared.EntryScoped {
			t.Fatal("admitted dungeon did not own its preparation")
		}
		w.adventureEliteEntryProbeUsed = true
		// The dispatcher invokes this only after the exit acknowledgement and
		// after releasing the active dungeon; no account roster is changed.
		w.endDungeonElitePreparation()
		if w.adventureElitePrepared != nil || w.adventureEliteEntryProbeUsed || w.role.WireID != 30000 {
			t.Fatal("run preparation survived exit or changed scene identity")
		}
	}
}

func TestDungeonExitPreservesTownElitePreparation(t *testing.T) {
	p := &adventureElitePreparation{Owner: 7, Channel: 22, Selected: [3]int64{8}}
	w := &worldSession{adventureElitePrepared: p, adventureEliteEntryProbeUsed: true}
	w.endDungeonElitePreparation()
	if w.adventureElitePrepared != p || !w.adventureEliteEntryProbeUsed {
		t.Fatal("ordinary town preparation was discarded")
	}
}
