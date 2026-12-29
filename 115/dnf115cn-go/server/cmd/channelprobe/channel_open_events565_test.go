package main

import "testing"

func TestChannelOpenEvents565FromScriptTypes(t *testing.T) {
	script := []byte("[dungeon]\n[/dungeon]\n[server] 2\n" +
		"   10 `黑鸦之境` 73 `[black_purgatory]` 0.0 ``\n" +
		"   11 `奥兹玛攻坚战` 76 `[ozma_raid]` 0.0 ``\n" +
		"   12 `奥兹玛攻坚战(单人)` 78 `[ozma_guide]` 0.0 ``\n" +
		"   14 `伊斯大陆` 81 `[ispins_legion]` 0.0 ``\n" +
		"   17 `苏醒之森` 96 `[foa_legion]` 0.0 ``\n" +
		"   22 `贝尔玛尔公国` 22 `[bel_myre_duchy]` 0.0 ``\n" +
		"   49 `美神维纳斯` 99 `[venus_legion]` 0.0 ``\n" +
		"   50 `末世录` 119 `[apocalypse]` 0.0 ``\n" +
		"   56 `雾岚黄昏战` 111 `[inae_dusk_war_raid]` 0.0 ``\n" +
		"   58 `狄瑞吉 : 终幕` 112 `[delezie_raid]` 0.0 ``\n" +
		"   63 `米歇尔 : 终焉之光` 121 `[michaela_raid]` 0.0 ``\n" +
		"[/server]\n")
	got := channelOpenEvents565(script)
	want := map[uint16]bool{482: true, 776: true, 680: true, 681: true, 627: true, 1007: true, 812: true, 899: true, 689: true}
	if len(got) != len(want) {
		t.Fatalf("events=%v want %d ids", got, len(want))
	}
	for _, id := range got {
		if !want[id] {
			t.Fatalf("unexpected event %d in %v", id, got)
		}
	}
	for i := 1; i < len(got); i++ {
		if got[i-1] >= got[i] {
			t.Fatalf("not strictly sorted: %v", got)
		}
	}
}

func TestChannelOpenEvents565PlainScriptHasNoEvents(t *testing.T) {
	script := []byte("[server] 1\n   22 `x` 22 `[bel_myre_duchy]` 0.0 ``\n   1 `trade` 3 `[trade]` 0.0 ``\n[/server]\n")
	if got := channelOpenEvents565(script); len(got) != 0 {
		t.Fatalf("ordinary channels produced events %v", got)
	}
}
