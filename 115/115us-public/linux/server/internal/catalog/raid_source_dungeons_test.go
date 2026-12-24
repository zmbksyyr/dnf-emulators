package catalog

import (
	"os"
	"sort"
	"testing"
)

// raidEntranceDungeonIDs lists the battle-room ids a native entrance declares.
// 雾神 keeps them in AsrahanRaidPhase, 人造神/雾岚 in the generic [PHASE]
// sections, 狄瑞吉 in the compiled CTP [PHASE] > [DUNGEONS] > [DUNGEON INFO]
// tree, one set per difficulty.
func raidEntranceDungeonIDs(e RaidEntrance) map[string][]uint32 {
	out := map[string][]uint32{}
	if e.Asrahan != nil {
		for mode, phase := range map[string]AsrahanRaidPhase{"normal": e.Asrahan.Normal, "hard": e.Asrahan.Hard} {
			ids := make([]uint32, 0, len(phase.Dungeons))
			for id := range phase.Dungeons {
				ids = append(ids, id)
			}
			out["asrahan/"+mode] = ids
		}
	}
	if e.SourceRules != nil {
		for mode, phases := range e.SourceRules.Modes {
			for _, p := range phases {
				ids := make([]uint32, 0, len(p.Dungeons))
				for id := range p.Dungeons {
					ids = append(ids, id)
				}
				if len(ids) > 0 {
					out["source/"+mode+"/"+p.Tag] = ids
				}
			}
		}
	}
	if e.Delezie != nil {
		for difficulty, m := range e.Delezie.Modes {
			if m == nil {
				continue
			}
			for _, p := range m.Phases {
				ids := make([]uint32, 0, len(p.Dungeons))
				for id := range p.Dungeons {
					ids = append(ids, id)
				}
				if len(ids) > 0 {
					out["delezie/"+difficulty.Name()+"/phase"] = ids
				}
			}
		}
	}
	return out
}

// TestNativeRaidEntranceDungeonsImport is the 批次② precondition: the gateway
// can only move a party into a raid room if the rooms these sources declare are
// importable from the same PVF as ordinary dungeons.
func TestNativeRaidEntranceDungeonsImport(t *testing.T) {
	path := os.Getenv("DFO_PVF_CORE_TEST_ARCHIVE")
	if path == "" {
		t.Skip("current PVF required")
	}
	a, err := OpenTestArchiveCached(path, os.Getenv("DFO_PVF_CORE_TEST_SHA256"))
	if err != nil {
		t.Fatal(err)
	}
	directory, err := ImportChannelDirectory(a)
	if err != nil {
		t.Fatal(err)
	}
	entries, err := ImportRaidEntrances(a, &directory)
	if err != nil {
		t.Fatal(err)
	}
	wanted := []uint32{93, 98, 107, 111, 112, 120}
	covered := 0
	for _, channel := range wanted {
		entry, ok := entries[channel]
		if !ok {
			t.Fatalf("channel %d has no raid entrance", channel)
		}
		sets := raidEntranceDungeonIDs(entry)
		names := make([]string, 0, len(sets))
		for name := range sets {
			names = append(names, name)
		}
		sort.Strings(names)
		if len(names) == 0 {
			t.Fatalf("channel %d (%s) declares no dungeon set at all", channel, entry.Path)
		}
		for _, name := range names {
			ids := sets[name]
			if len(ids) == 0 {
				t.Logf("channel %d %s declares no dungeon ids (CTP source)", channel, name)
				continue
			}
			sort.Slice(ids, func(i, j int) bool { return ids[i] < ids[j] })
			catalog, err := ImportRuntimeDungeons(a, ids)
			if err != nil {
				t.Fatalf("channel %d %s: %v", channel, name, err)
			}
			missing := make([]uint32, 0, len(ids))
			for _, id := range ids {
				if _, ok := catalog.Dungeons[id]; !ok {
					missing = append(missing, id)
				}
			}
			if len(missing) > 0 {
				t.Fatalf("channel %d %s declares %d rooms, %v are not importable (skipped=%v)", channel, name, len(ids), missing, catalog.Skipped)
			}
			t.Logf("channel %d %s: %d rooms importable, first=%d", channel, name, len(ids), ids[0])
		}
		covered++
	}
	if covered != len(wanted) {
		t.Fatalf("only %d of %d raid channels surveyed", covered, len(wanted))
	}
}
