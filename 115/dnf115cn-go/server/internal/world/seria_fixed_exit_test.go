package world

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"path/filepath"
	"sort"
	"testing"
)

// 2026-09-16 用户实测:出赛丽亚房间落到进房前站的位置(396,269 / 622,193 …),每次
// 不一样。当前 PVF 城镇地图用零尺寸的 `[town movable area]` 记录标出"从房间出来的
// 固定落点"(38/0 指向 38/1 的 `622 196 0 0`),出口必须落在那里;没有零尺寸记录的
// 城镇(40/0 只有门 `473 127 100 30`)取门中心贴到可行走区。不写死坐标,全部从
// 当前 world.json 读取。
func TestSeriaExitLandsOnFixedTownExit(t *testing.T) {
	c, err := catalog.LoadWorld("../../../data/catalog/world.json")
	if err != nil {
		t.Fatal(err)
	}
	ctx := context.Background()
	store, err := characters.Open(filepath.Join(t.TempDir(), "exit.sqlite"))
	if err != nil {
		t.Fatal(err)
	}
	defer store.Close()
	if err = store.OpenWorld(ctx); err != nil {
		t.Fatal(err)
	}
	role, err := store.Create(ctx, "FixedExit", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	role.Level = 15
	// 找一个"城镇区域 → 赛丽亚房间"存在零尺寸记录的区域对(艾尔文防线是当前 PVF 的例子)。
	var town, room catalog.WorldArea
	var exit catalog.Portal
	found := false
	keys := make([]string, 0, len(c.Areas))
	for k := range c.Areas {
		keys = append(keys, k)
	}
	sort.Strings(keys)
	for _, k := range keys {
		a := c.Areas[k]
		for _, p := range a.Portals {
			dest, ok := c.Areas[catalog.AreaKey(p.Town, p.Area)]
			if ok && dest.SeriaReturnWarp && p.Bounds[2] == 0 && p.Bounds[3] == 0 && a.MinimumLevel <= 15 {
				town, room, exit, found = a, dest, p, true
			}
		}
		if found {
			break
		}
	}
	if !found {
		t.Skip("current PVF has no zero-size Seria exit record")
	}
	// 进房前站在离固定出口很远的可行走点。
	walk := town.Walkable[0]
	inside := characters.Position{Town: town.Town, Area: town.Area, X: uint16(walk[0] + walk[2]/2), Y: uint16(walk[1] + walk[3]/2)}
	if inside.X == uint16(exit.Bounds[0]) && inside.Y == uint16(exit.Bounds[1]) {
		inside.X++
	}
	s := Session{Catalog: &c, Store: store, Role: role, Position: inside}
	relogin, err := s.ReloginPosition()
	if err != nil {
		t.Fatal(err)
	}
	if relogin.Town != room.Town || relogin.Area != room.Area || relogin.Return == nil || relogin.Return.Town != town.Town || relogin.Return.Area != town.Area {
		t.Fatalf("relogin did not enter the owning Seria room: %+v", relogin)
	}
	s.Position = relogin
	packets, err := s.PreviousVillage(nil)
	if err != nil {
		t.Fatal(err)
	}
	if len(packets) != 2 || s.Position.Town != town.Town || s.Position.Area != town.Area || s.Position.X != uint16(exit.Bounds[0]) || s.Position.Y != uint16(exit.Bounds[1]) {
		t.Fatalf("direct exit must land on the fixed town exit %v, got %+v", exit.Bounds[:2], s.Position)
	}
	if s.Position.X == inside.X && s.Position.Y == inside.Y {
		t.Fatal("exit landed on the pre-entry position instead of the fixed exit")
	}
	saved, err := store.LoadPosition(ctx, role.ID, c.Source.Checksum, characters.Position{})
	if err != nil || saved.X != uint16(exit.Bounds[0]) || saved.Y != uint16(exit.Bounds[1]) {
		t.Fatalf("fixed exit not persisted: %+v %v", saved, err)
	}
}
