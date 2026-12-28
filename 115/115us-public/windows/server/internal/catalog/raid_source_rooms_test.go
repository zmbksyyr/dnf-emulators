package catalog

import (
	"os"
	"testing"
)

func TestSourceRoomPlanFromNativeEntrances(t *testing.T) {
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
	// A raid battle room entered through the ordinary CMD2062 path only works if
	// the boot catalog carries it: that catalog is list/dungeon.lst plus the
	// world gate rows (importFullDungeons).
	script, err := ReadScript(a, "list/dungeon.lst")
	if err != nil {
		t.Fatal(err)
	}
	rows, err := ParseIndex(script.Cells)
	if err != nil {
		t.Fatal(err)
	}
	listed := make(map[uint32]bool, len(rows))
	for _, row := range rows {
		listed[row.ID] = true
	}
	for _, want := range []struct {
		channel                 uint32
		mode                    string
		rooms                   int
		timeout, delay, minimum uint32
	}{
		// Rooms, clock and preparing delay are the numbers the current inner PVF
		// declares; they are what the 开战 burst is allowed to publish.
		{93, "normal", 18, 900, 3, 2}, {93, "hard", 18, 600, 3, 2},
		{98, "normal", 14, 9999, 5, 2}, {107, "normal", 14, 9999, 5, 2},
		{111, "normal", 2, 1800, 5, 2},
		// 人造神纳波尔 declares no [HARD PHASE TIME OVER] at all, so its hard
		// mode runs on the one clock the source did declare. Publishing 0 here
		// left the client with no countdown frame at all.
		{98, "hard", 14, 9999, 5, 2}, {107, "hard", 14, 9999, 5, 2},
		// 狄瑞吉 declares its battle rooms in the compiled CTP phase tree: the
		// header clock is 9999/4s and each mode carries its own qualification.
		{112, "normal", 30, 9999, 4, 2}, {112, "hard", 18, 9999, 4, 1},
		{120, "single", 8, 9999, 4, 2}, {120, "match", 10, 9999, 4, 2},
	} {
		entry, ok := entries[want.channel]
		if !ok {
			t.Fatalf("channel %d has no entrance", want.channel)
		}
		plan, ok := entry.SourceRoomPlan(want.mode)
		if !ok || len(plan.Rooms) == 0 {
			t.Fatalf("channel %d mode %s has no source room plan (path %s)", want.channel, want.mode, entry.Path)
		}
		if len(plan.Rooms) != want.rooms {
			t.Fatalf("channel %d mode %s: rooms %d, source declares %d", want.channel, want.mode, len(plan.Rooms), want.rooms)
		}
		if plan.Timeout != want.timeout {
			t.Fatalf("channel %d mode %s: phase clock %d, source declares %d", want.channel, want.mode, plan.Timeout, want.timeout)
		}
		if plan.StartDelay != want.delay {
			t.Fatalf("channel %d mode %s: start delay %d, source declares %d", want.channel, want.mode, plan.StartDelay, want.delay)
		}
		if plan.MinimumClear != want.minimum {
			t.Fatalf("channel %d mode %s: minimum clear %d, source declares %d", want.channel, want.mode, plan.MinimumClear, want.minimum)
		}
		if plan.MinimumClear == 0 || plan.MinimumClear > uint32(len(plan.Rooms)) {
			t.Fatalf("channel %d mode %s: minimum clear %d outside room count %d", want.channel, want.mode, plan.MinimumClear, len(plan.Rooms))
		}
		catalog, err := ImportRuntimeDungeons(a, plan.Rooms)
		if err != nil {
			t.Fatalf("channel %d: %v", want.channel, err)
		}
		for _, id := range plan.Rooms {
			if _, ok := catalog.Dungeons[id]; !ok {
				t.Fatalf("channel %d room %d is not a runtime dungeon", want.channel, id)
			}
			if !listed[id] {
				t.Fatalf("channel %d room %d is absent from list/dungeon.lst, so CMD2062 cannot reach it", want.channel, id)
			}
		}
		t.Logf("channel %d %s: rooms=%d tag=%s timeout=%d minimum_clear=%d coin=%d", want.channel, want.mode, len(plan.Rooms), plan.PhaseTag, plan.Timeout, plan.MinimumClear, plan.CoinLimit)
	}
	// Each Delezie mode resolves its own phase tree: no mode may hand back
	// another mode's room set. Which modes a channel exposes is decided by
	// ModeForChannel when the team is created (TestDelezieModeNativePVF pins
	// that 120 refuses normal/hard and 112 refuses single/match), so the plan
	// itself is mode-keyed only.
	if entries[112].Delezie == nil || entries[120].Delezie != entries[112].Delezie {
		t.Fatal("Delezie rules are not the shared source rules")
	}
	counts := map[string]int{}
	for _, mode := range []string{"normal", "hard", "single", "match"} {
		plan, ok := entries[112].SourceRoomPlan(mode)
		if !ok {
			t.Fatalf("Delezie mode %s resolved no plan", mode)
		}
		counts[mode] = len(plan.Rooms)
	}
	if counts["normal"] == counts["hard"] || counts["single"] == counts["match"] || counts["normal"] == counts["single"] {
		t.Fatalf("Delezie modes collapsed onto one room set: %v", counts)
	}
	if _, ok := entries[112].SourceRoomPlan("unknown"); ok {
		t.Fatal("unknown Delezie mode resolved a plan")
	}
}
