package quest

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"path/filepath"
	"sort"
	"testing"
)

// “开始下个任务”只能进入已接受且尚未通关的 `[clear map]` 任务副本;通关记账后
// 该任务不再是候选;没有候选时报错(调用方回退为返回城镇)。不写死任务/副本 ID,
// 候选来自当前 PVF 任务表与任务副本表。
func TestNextClearMapDungeonFollowsAcceptedUnclearedQuests(t *testing.T) {
	const source = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	starter, err := catalog.LoadStarter("../../../data/catalog/starter.json", source)
	if err != nil {
		t.Fatal(err)
	}
	quests, err := catalog.LoadQuests("../../../data/catalog/quests.json")
	if err != nil {
		t.Fatal(err)
	}
	gameplay, err := catalog.LoadGameplay("../../../data/catalog/gameplay.json", source)
	if err != nil {
		t.Fatal(err)
	}
	mazes, err := catalog.LoadDungeons("../../../data/catalog/quest-dungeons.json", source)
	if err != nil {
		t.Fatal(err)
	}
	var ids []int
	byQuest := map[uint16]catalog.Dungeon{}
	for _, m := range mazes.Dungeons {
		d, ok := quests.Quests[uint32(m.QuestID)]
		if m.QuestID == 0 || !ok || d.Kind != "[clear map]" || !objective(d) || m.MinimumLevel > 15 {
			continue
		}
		if _, seen := byQuest[m.QuestID]; !seen {
			byQuest[m.QuestID] = m
			ids = append(ids, int(m.QuestID))
		}
	}
	sort.Ints(ids)
	if len(ids) < 2 {
		t.Fatalf("current PVF exposes fewer than two clear-map story mazes: %v", ids)
	}
	first, second := uint16(ids[0]), uint16(ids[1])
	store, err := characters.Open(filepath.Join(t.TempDir(), "next.db"))
	if err != nil {
		t.Fatal(err)
	}
	defer store.Close()
	ctx := context.Background()
	if err = store.OpenQuests(ctx); err != nil {
		t.Fatal(err)
	}
	if err = store.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	role, err := store.Create(ctx, "NextMaze", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	role.Level = 15
	session := Session{Dungeons: &mazes, Catalog: &quests, Gameplay: &gameplay, Starter: &starter, Store: store, Role: role}
	if _, err = session.NextClearMapDungeon(0); err == nil {
		t.Fatal("no accepted quest must yield no next maze")
	}
	if err = store.AcceptQuest(ctx, role.ID, second, source, 1); err != nil {
		t.Fatal(err)
	}
	if err = store.AcceptQuest(ctx, role.ID, first, source, 1); err != nil {
		t.Fatal(err)
	}
	next, err := session.NextClearMapDungeon(0)
	if err != nil {
		t.Fatal(err)
	}
	if next.QuestID != first || next.ID != byQuest[first].ID {
		t.Fatalf("expected lowest accepted quest %d maze %d, got quest %d maze %d", first, byQuest[first].ID, next.QuestID, next.ID)
	}
	// A different accepted quest may use the same dungeon id and another maze.
	if _, err = session.NextClearMapDungeon(next.ID); err != nil {
		t.Fatal("same-dungeon story continuation incorrectly excluded", err)
	}
	if err = session.ClearMap(uint32(quests.Quests[uint32(first)].ObjectiveCells[0].Value)); err != nil {
		t.Fatal(err)
	}
	next, err = session.NextClearMapDungeon(byQuest[first].ID)
	if err != nil {
		t.Fatal(err)
	}
	if next.QuestID != second || next.ID != byQuest[second].ID {
		t.Fatalf("expected second quest %d maze %d after clearing the first, got quest %d maze %d", second, byQuest[second].ID, next.QuestID, next.ID)
	}
	if err = session.ClearMap(uint32(quests.Quests[uint32(second)].ObjectiveCells[0].Value)); err != nil {
		t.Fatal(err)
	}
	if _, err = session.NextClearMapDungeon(byQuest[second].ID); err == nil {
		t.Fatal("cleared quests must not be offered again")
	}
}
