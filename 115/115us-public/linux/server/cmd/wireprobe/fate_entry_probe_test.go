package main

import (
	"fmt"
	"os"
	"strings"
	"testing"

	"dfolan/internal/catalog"
	"dfolan/internal/catalog/pvf"
	"dfolan/internal/dungeon"
	"dfolan/internal/game/protocol"
)

// 阶段 0 取证探针（不改协议）：通用进场链路（SemiRaid 红门走的 prepareDungeonEntry）
// 能不能装载 400001963「命运抉择：混沌的余响」。它既不在 list/worldmap.lst 里，也没有
// 任何 .wdm 世界地图，所以客户端不会主动选它；进图必须由服务端指定副本 ID。
// 这条测试离线回答「服务端能不能给」，实机回答的是「客户端能不能跑」。
func TestFateChoiceEntryFromSource(t *testing.T) {
	path := os.Getenv("DFO_PVF_CORE_TEST_ARCHIVE")
	if path == "" {
		t.Skip("set DFO_PVF_CORE_TEST_ARCHIVE for the fate choice entry probe")
	}
	a, err := pvf.OpenReadOnly(pvf.Options{Path: path, MaxBytes: 1024 * 1024 * 1024}, os.Getenv("DFO_PVF_CORE_TEST_SHA256"))
	if err != nil {
		t.Fatal(err)
	}
	defer func() { _ = a.Close() }()
	dir, err := catalog.ImportChannelDirectory(a)
	if err != nil {
		t.Fatal(err)
	}
	var lines []string
	for _, channelType := range dir.Types() {
		attr, ok := dir.ByType[channelType]
		if !ok || attr.GuideDungeon == 0 {
			continue
		}
		lines = append(lines, fmt.Sprintf("type=%d guide=%d town=%d/%d legion=%t raid=%t pre=%t semi=%t panel=%q slot=%d",
			attr.Type, attr.GuideDungeon, attr.Town, attr.TownArea, attr.IsLegion, attr.IsRaid, attr.IsPreRaid, attr.IsSemiRaid,
			attr.Panel, attr.SlotDungeon))
	}
	os.WriteFile("D:/DFO/115US/temp/guide_types.txt", []byte(strings.Join(lines, "\n")), 0o600)
	t.Logf("带 [guide dungeon index] 的频道类型共 %d 个，清单已写 temp/guide_types.txt", len(lines))

	c, err := catalog.ImportDungeons(a, []uint32{400001963})
	if err != nil {
		t.Fatal(err)
	}
	d, ok := c.Dungeons[400001963]
	if !ok {
		t.Fatal("400001963 不在直读副本目录里")
	}
	t.Logf("定义: minLevel=%d basis=%d tutorial=%v noFatigue=%t",
		d.MinimumLevel, d.BasisLevel, d.Tutorial, d.NoFatigue)

	for _, level := range []byte{100, 115} {
		s, err := dungeon.Select(c, protocol.DungeonSelection{ID: 400001963, Difficulty: 0, Party: 65535}, level, map[uint16]bool{})
		if err != nil {
			t.Logf("level=%d Select 被拒: %v", level, err)
			continue
		}
		t.Logf("level=%d 会话成立: map=%d 入口场景=%d maze=%d 怪物=%d",
			level, s.Room.Map, s.EntrySceneMap, s.Maze.Index, len(s.Monsters))
	}
}
