package world

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/hex"
	"path/filepath"
	"testing"
)

// 2026-09-16 v74 实测(runtime/diagnostic-v74-20260916-041750):角色 9 在赛丽亚房间
// 里走右侧传送回艾尔文防线,客户端自己挑的落点 (709,162) 与 (733,145) 两次都被
// validateTransition 以 "outside source walkable area and entry portal" 拒绝,用户报
// "右边传送无法传送回原来的地图"。当前 PVF 里 38/0 指回 38/1 的零尺寸记录是
// `622 196`,退回这个固定出口后必须提交成功。
func TestSeriaRoomExitFallsBackToTheFixedExitWhenTheClientPicksAnInvalidLanding(t *testing.T) {
	catalogue, err := catalog.LoadWorld("../../../data/catalog/world.json")
	if err != nil {
		t.Fatal(err)
	}
	store, err := characters.Open(filepath.Join(t.TempDir(), "seria-exit.db"))
	if err != nil {
		t.Fatal(err)
	}
	defer store.Close()
	if err = store.OpenWorld(context.Background()); err != nil {
		t.Fatal(err)
	}
	role, err := store.Create(context.Background(), "SeriaExit", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	role.Level = 15
	for _, captured := range []string{
		"2600000000000000c502a2000526000000010000000000000500000000000000",
		"2600000000000000dd0291000526000000010000000000000500000000000000",
	} {
		request, err := hex.DecodeString(captured)
		if err != nil {
			t.Fatal(err)
		}
		origin := characters.Position{Town: 39, Area: 0, X: 596, Y: 176}
		session := Session{Catalog: &catalogue, Store: store, Role: role,
			Position: characters.Position{Town: 38, Area: 1, X: 544, Y: 311, Return: &origin}}
		if _, err = session.Handle(36, request); err != nil {
			t.Fatalf("captured seria exit %s still rejected: %v", captured, err)
		}
		if session.Position.Town != 38 || session.Position.Area != 0 || session.Position.X != 622 || session.Position.Y != 196 {
			t.Fatalf("captured seria exit %s landed at %+v", captured, session.Position)
		}
	}
}
