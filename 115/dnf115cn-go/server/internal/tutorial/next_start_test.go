package tutorial

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"path/filepath"
	"testing"
)

// “开始下个任务”:结果窗 CMD72 {1,1,1} 之后当前客户端不再发 CMD16(v70 实测),
// 服务端用 Start 直接推送疲劳/副本信息/起始地图;推送内容与 CMD16 路径一致
// (只少一条选图应答),且同一会话不能重复开始。
func TestNextQuestDungeonStartsWithoutSelection(t *testing.T) {
	const source = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	mazes, err := catalog.LoadDungeons("../../../data/catalog/quest-dungeons.json", source)
	if err != nil {
		t.Fatal(err)
	}
	var maze *catalog.Dungeon
	for i := range mazes.Dungeons {
		if mazes.Dungeons[i].QuestID != 0 {
			maze = &mazes.Dungeons[i]
			break
		}
	}
	if maze == nil {
		t.Fatal("current PVF exposes no story maze")
	}
	ctx := context.Background()
	store, err := characters.Open(filepath.Join(t.TempDir(), "next.db"))
	if err != nil {
		t.Fatal(err)
	}
	defer store.Close()
	if err = store.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	role, err := store.Create(ctx, "NextStart", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	// 疲劳扣除由 characters 库的 fatigue 列决定,这里只验证推送形状,不计疲劳。
	free := *maze
	free.NoFatigue = true
	session, err := NewQuestDungeon(free, uint16(role.ID))
	if err != nil {
		t.Fatal(err)
	}
	session.Store = store
	session.Role = role.ID
	session.Gameplay = &catalog.Gameplay{}
	session.Run = "next-start"
	packets, err := session.Start()
	if err != nil {
		t.Fatalf("next quest dungeon start rejected: %v", err)
	}
	if len(packets) != 2 || packets[0].Kind != 0 || packets[0].ID != 28 || packets[1].Kind != 0 || packets[1].ID != 29 || len(packets[0].Body) == 0 || len(packets[1].Body) == 0 {
		t.Fatalf("dungeon info then start map expected, got %+v", packets)
	}
	if !session.Active || session.StartedAt.IsZero() {
		t.Fatal("started session must be active with a start time")
	}
	if _, err = session.Start(); err == nil {
		t.Fatal("a started session must not start again")
	}
	if _, err = session.Handle(16, make([]byte, 32)); err == nil {
		t.Fatal("a started session must reject a late dungeon selection")
	}
}
