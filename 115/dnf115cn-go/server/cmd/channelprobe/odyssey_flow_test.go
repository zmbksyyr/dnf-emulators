package main

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/binary"
	"path/filepath"
	"testing"
)

// odysseyForTest loads the projected odyssey catalogs exactly the way the
// server does at startup: the rule file plus its dungeons, both keyed to the
// current PVF checksum.
func odysseyForTest(t *testing.T) odysseyRuntime {
	t.Helper()
	rules, e := catalog.LoadOdyssey("../../../data/catalog/odyssey.json", boosterSource)
	if e != nil {
		t.Fatal(e)
	}
	dungeons, e := catalog.LoadDungeons("../../../data/catalog/odyssey-dungeons.json", boosterSource)
	if e != nil {
		t.Fatal(e)
	}
	return odysseyRuntime{Rules: rules, Dungeons: dungeons, Ready: true}
}

func odysseyStore(t *testing.T, name string) *characters.Store {
	t.Helper()
	store, e := characters.Open(filepath.Join(t.TempDir(), name+".db"))
	if e != nil {
		t.Fatal(e)
	}
	t.Cleanup(func() { store.Close() })
	if e = store.OpenGameplay(context.Background()); e != nil {
		t.Fatal(e)
	}
	return store
}

// Every reward the current rule file names must resolve to a page the bag code
// actually knows. A reward with no page would be refused at grant time, which
// on the create path means the new character silently loses its box.
func TestEveryOdysseyRewardResolvesToASourcedPage(t *testing.T) {
	runtime := odysseyForTest(t)
	if len(runtime.Rules.RewardItems) == 0 {
		t.Fatal("the rule file's rewards were not resolved")
	}
	for id, def := range runtime.Rules.RewardItems {
		if !def.Stackable {
			continue
		}
		if _, _, ok := characters.StackableSlotRange(def.Kind); !ok {
			t.Errorf("odyssey reward %d kind %q has no sourced bag page", id, def.Kind)
		}
	}
	for _, id := range runtime.Rules.CreateReward {
		if _, ok := runtime.Rules.RewardItems[id]; !ok {
			t.Errorf("create reward %d was not resolved", id)
		}
	}
	for _, entry := range runtime.Rules.LevelReward {
		if _, ok := runtime.Rules.RewardItems[entry.Item]; !ok {
			t.Errorf("level reward %d was not resolved", entry.Item)
		}
	}
}

// The create reward is the one thing a new odyssey character receives, so it
// has to be in the bag the entry packet reports, and exactly once.
func TestOdysseyCreateRewardLandsInTheBagOnce(t *testing.T) {
	ctx := context.Background()
	runtime := odysseyForTest(t)
	store := odysseyStore(t, "odyssey-create")
	role, e := store.Create(ctx, "OdysseyBox", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	first, e := runtime.GrantCreateReward(ctx, store, role.ID)
	if e != nil {
		t.Fatal(e)
	}
	if len(first) != len(runtime.Rules.CreateReward) || len(first) == 0 {
		t.Fatalf("create reward granted %d rows for %d source items", len(first), len(runtime.Rules.CreateReward))
	}
	for _, row := range first {
		if row.Slot < 65 || row.Slot > 120 || row.Quantity != 1 {
			t.Fatalf("create reward row is not on the consumable page: %+v", row)
		}
	}
	replay, e := runtime.GrantCreateReward(ctx, store, role.ID)
	if e != nil {
		t.Fatal(e)
	}
	if len(replay) != len(first) || replay[0].Slot != first[0].Slot {
		t.Fatalf("create reward replay changed the bag: %+v then %+v", first, replay)
	}
	items, e := store.Items(ctx, role.ID)
	if e != nil {
		t.Fatal(e)
	}
	count := 0
	for _, item := range items {
		for _, row := range first {
			if item.Template == row.Template {
				count++
			}
		}
	}
	if count != len(first) {
		t.Fatalf("bag holds %d of the %d create reward rows", count, len(first))
	}
}

// Only a tier the source lists is a legal odyssey maze, and only once the
// character has reached its level: the level is granted by clearing, so
// entering early would skip the source's progression.
func TestOdysseyChooseOnlyAcceptsListedTiersAtLevel(t *testing.T) {
	runtime := odysseyForTest(t)
	tier := runtime.Rules.DungeonByLevel[0]
	request := make([]byte, 32)
	binary.LittleEndian.PutUint32(request, tier.Dungeon)
	if _, e := runtime.Choose(request, byte(tier.Level)); e != nil {
		t.Fatalf("listed tier %d at its own level: %v", tier.Dungeon, e)
	}
	if byte(tier.Level) > 1 {
		if _, e := runtime.Choose(request, byte(tier.Level-1)); e == nil {
			t.Fatalf("tier %d was accepted below level %d", tier.Dungeon, tier.Level)
		}
	}
	unlisted := make([]byte, 32)
	binary.LittleEndian.PutUint32(unlisted, 999999999)
	if _, e := runtime.Choose(unlisted, 115); e == nil {
		t.Fatal("an unlisted dungeon was accepted as an odyssey tier")
	}
	if _, e := runtime.Choose(request[:16], byte(tier.Level)); e == nil {
		t.Fatal("a short selection envelope was accepted")
	}
}

// Clearing a tier is what grants the level, and the level carries the rule
// file's own reward item. Both writes must be visible through the same store
// the entry packet reads.
func TestOdysseyAdvanceGrantsTheSourceLevelAndReward(t *testing.T) {
	ctx := context.Background()
	runtime := odysseyForTest(t)
	gameplay, e := catalog.LoadGameplay("../../../data/catalog/gameplay.json", boosterSource)
	if e != nil {
		t.Fatal(e)
	}
	store := odysseyStore(t, "odyssey-advance")
	role, e := store.Create(ctx, "OdysseyClear", 0, make([]byte, 12))
	if e != nil {
		t.Fatal(e)
	}
	// The level 60 tier is the first one the rule file attaches a reward to.
	var dungeon uint32
	for _, entry := range runtime.Rules.LevelReward {
		if entry.Level != 60 {
			continue
		}
		dungeon = 0
		for _, tier := range runtime.Rules.GrowUpLevelOnClear {
			if tier.Level == entry.Level {
				dungeon = tier.Dungeon
			}
		}
		if dungeon == 0 {
			t.Fatal("level 60 has a reward but no clear tier")
		}
		level, items, e := runtime.Advance(ctx, store, gameplay, role.ID, dungeon, 1)
		if e != nil {
			t.Fatal(e)
		}
		if level != 60 {
			t.Fatalf("advance left the character at level %d", level)
		}
		if len(items) != 1 || items[0] != entry.Item {
			t.Fatalf("advance granted %v, source says %d", items, entry.Item)
		}
		break
	}
	if dungeon == 0 {
		t.Fatal("the current rule file has no level 60 reward tier")
	}
}
