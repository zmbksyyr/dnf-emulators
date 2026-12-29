package main

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/binary"
	"fmt"
	"os"
)

// odysseyRuntime is the server half of Arad Odyssey. Everything it decides
// comes from contents/2026/aradodyssey/etc/aradodyssey.etc via
// data/catalog/odyssey.json (+ the projected dungeons), never from literals.
//
// The odyssey character is the client's own mode byte
// (characters.CharacterModeOdyssey); the source's [dungeon list by level] is
// the only legal maze table for it, and [grow up level on dungeon clear] is the
// only progression. Both are used verbatim.
type odysseyRuntime struct {
	Rules    catalog.Odyssey
	Dungeons catalog.Dungeons
	Ready    bool
	Problem  string
}

// loadOdysseyRuntime reads the projected odyssey catalogs. It is optional: a
// missing file only disables the odyssey branch, so an ordinary server start
// keeps behaving exactly as before.
func loadOdysseyRuntime(path, dungeonsPath, checksum string) odysseyRuntime {
	rules, e := catalog.LoadOdyssey(path, checksum)
	if e != nil {
		if os.IsNotExist(e) {
			return odysseyRuntime{Problem: "odyssey rule catalog absent: " + e.Error()}
		}
		return odysseyRuntime{Problem: e.Error()}
	}
	dungeons, e := catalog.LoadDungeons(dungeonsPath, checksum)
	if e != nil {
		return odysseyRuntime{Problem: e.Error()}
	}
	return odysseyRuntime{Rules: rules, Dungeons: dungeons, Ready: true}
}

// Choose picks the maze an odyssey character asked for.
//
// The request carries the dungeon the client selected in its own odyssey list.
// Only a dungeon the source lists is accepted, and only while the character has
// reached that tier: entering a later tier early would skip the source's level
// progression, and clearing is what grants the next level. Re-running a tier
// the character has already passed stays allowed, because the source grants a
// level per dungeon instead of locking the finished one.
func (o odysseyRuntime) Choose(request []byte, level byte) (catalog.Dungeon, error) {
	if !o.Ready {
		return catalog.Dungeon{}, fmt.Errorf("odyssey catalog unavailable")
	}
	if len(request) != 32 {
		return catalog.Dungeon{}, fmt.Errorf("invalid current dungeon selection envelope")
	}
	id := binary.LittleEndian.Uint32(request)
	tier, listed := o.tierOf(id)
	if !listed {
		return catalog.Dungeon{}, fmt.Errorf("dungeon %d is not an odyssey tier", id)
	}
	if uint32(level) < tier.Level {
		return catalog.Dungeon{}, fmt.Errorf("odyssey tier %d unlocks at level %d", id, tier.Level)
	}
	d, e := o.Dungeons.Find(id)
	if e != nil {
		return catalog.Dungeon{}, e
	}
	if uint32(level) < d.MinimumLevel {
		return catalog.Dungeon{}, fmt.Errorf("odyssey dungeon %d needs level %d", id, d.MinimumLevel)
	}
	return d, nil
}

func (o odysseyRuntime) tierOf(dungeon uint32) (catalog.OdysseyLevelDungeon, bool) {
	for _, entry := range o.Rules.DungeonByLevel {
		if entry.Dungeon == dungeon {
			return entry, true
		}
	}
	return catalog.OdysseyLevelDungeon{}, false
}

// Advance places the character at the level the source grants for clearing the
// dungeon and returns the reward items that level carries.
//
// The level write goes through the experience owner (Store.AddExperience) so
// every existing reader - the entry envelope, the quest panel, the settlement
// result - reports the new level without a second source of truth. The event
// key makes a replayed clear a no-op, exactly like the quest receipts.
func (o odysseyRuntime) Advance(ctx context.Context, store *characters.Store, gameplay catalog.Gameplay, role int64, dungeon uint32, level byte) (byte, []uint32, error) {
	if !o.Ready {
		return level, nil, nil
	}
	target, ok := o.Rules.OdysseyLevelAfterClear(dungeon)
	if !ok {
		return level, nil, fmt.Errorf("odyssey dungeon %d has no source clear level", dungeon)
	}
	if target > 255 {
		return level, nil, fmt.Errorf("odyssey clear level %d exceeds the protocol", target)
	}
	if target <= uint32(level) {
		return level, nil, nil
	}
	want := gameplay.ExperienceForLevel(byte(target))
	total, e := store.TotalExperience(ctx, role)
	if e != nil {
		return level, nil, e
	}
	if want > total {
		key := fmt.Sprintf("odyssey-level:%s:%d:%d", gameplay.Source.Checksum, role, target)
		if total, _, e = store.AddExperience(ctx, role, key, want-total, gameplay.Level); e != nil {
			return level, nil, e
		}
	}
	if reached := gameplay.Level(total); reached < byte(target) {
		return level, nil, fmt.Errorf("odyssey level %d unreachable from the current experience table", target)
	}
	var items []uint32
	if item, ok := o.Rules.OdysseyRewardForLevel(target); ok {
		if _, e = o.grant(ctx, store, role, fmt.Sprintf("odyssey-level-reward:%s:%d:%d", gameplay.Source.Checksum, role, target), item, 1); e != nil {
			return level, nil, e
		}
		items = append(items, item)
	}
	return byte(target), items, nil
}

// grant places one source reward item on the page the item's own PVF script
// selects. A stackable lands on its [stackable type] page (the odyssey rewards
// are booster boxes, so that is the consumable page); anything the indices
// resolve as equipment keeps the equipment page. The item's exact placement is
// never guessed here - it comes from catalog.OdysseyItem, which was read from
// the item's own script.
func (o odysseyRuntime) grant(ctx context.Context, store *characters.Store, role int64, origin string, item uint32, count uint32) (characters.Item, error) {
	def, ok := o.Rules.RewardItems[item]
	if !ok {
		return characters.Item{Template: item}, fmt.Errorf("odyssey reward %d has no source item definition", item)
	}
	if def.Stackable {
		return store.GrantBagItem(ctx, role, origin, def.Item, count, def.StackLimit, def.Kind)
	}
	return store.Collect(ctx, role, origin, def.Item, 0)
}

// GrantCreateReward hands the new odyssey character the source's [create
// reward]. The receipt key includes the PVF checksum and the character id, so
// the same item cannot be created twice for one character from one rule file.
//
// It returns the stored rows rather than just the templates: the caller pushes
// them to the bag (space 0) so the reward is visible in the same session the
// character was created in, and the row already carries the slot the store
// chose.
func (o odysseyRuntime) GrantCreateReward(ctx context.Context, store *characters.Store, role int64) ([]characters.Item, error) {
	if !o.Ready {
		return nil, nil
	}
	var items []characters.Item
	for _, item := range o.Rules.CreateReward {
		stored, e := o.grant(ctx, store, role, fmt.Sprintf("odyssey-create-reward:%s:%d:%d", o.Rules.Source.Checksum, role, item), item, 1)
		if e != nil {
			return items, e
		}
		items = append(items, stored)
	}
	return items, nil
}
