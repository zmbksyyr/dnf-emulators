package tutorial

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"path/filepath"
	"testing"
)

// 【§8 防复发锁 / DNF-004/030】当前客户端结算窗 146e426a0 对所有非教程副本在结果动画后
// 都发送空包 CMD69;回包处理器 1456a37e0 对非 `[event dungeon]` 副本直接把结果窗切到
// 状态 2 才显示底部按钮。任务(剧情)副本必须应答 CMD69,否则"通关奖励"下方没有按钮。
// v69 实测该客户端对剧情副本在 CMD69 之后还发 CMD70/71,同样必须应答(空牌面),
// 否则按钮显示但空格/F12 不发 CMD72。
func TestQuestDungeonAnswersResultScrollWithoutCards(t *testing.T) {
	ctx := context.Background()
	store, err := characters.Open(filepath.Join(t.TempDir(), "scroll.db"))
	if err != nil {
		t.Fatal(err)
	}
	defer store.Close()
	if err = store.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	if err = store.OpenQuests(ctx); err != nil {
		t.Fatal(err)
	}
	role, err := store.Create(ctx, "ResultScroll", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	story := Session{Active: true, Normal: true, Completed: true, Loaded: true, Role: role.ID, Store: store,
		Gameplay: &catalog.Gameplay{}, Dungeon: catalog.Dungeon{QuestID: 3146}, Run: "story",
		ResultPackets: []Packet{{ID: 35}}}
	if story.cardsEnabled() {
		t.Fatal("story dungeon must not open the card chain")
	}
	packets, err := story.Settlement(69, nil)
	if err != nil {
		t.Fatalf("story dungeon result scroll rejected: %v", err)
	}
	if len(packets) != 1 || packets[0].Kind != 1 || packets[0].ID != 69 || len(packets[0].Body) != 1 || packets[0].Body[0] != 1 {
		t.Fatalf("result scroll ack=%+v", packets)
	}
	// v69 实测:该客户端在 CMD69 应答后对剧情副本仍发 CMD70/71;拒绝会让结果窗
	// 停在等待态(空格/F12 无效)。空牌面应答,不得发放任何奖励。
	layout, err := story.Settlement(70, nil)
	if err != nil {
		t.Fatalf("story dungeon card layout rejected: %v", err)
	}
	if len(layout) != 1 || layout[0].Kind != 1 || layout[0].ID != 70 || len(layout[0].Body) != 17 {
		t.Fatalf("card layout=%+v", layout)
	}
	selected, err := story.Settlement(71, []byte{0, 0})
	if err != nil {
		t.Fatalf("story dungeon card selection rejected: %v", err)
	}
	if len(selected) != 1 || selected[0].Kind != 1 || selected[0].ID != 71 || string(selected[0].Body) != string(gamewire.TutorialSelectedCard(0, 0, 0)) {
		t.Fatalf("story dungeon must reveal an empty card without rewards: %+v", selected)
	}
	if balance, err := store.Gold(ctx, role.ID); err != nil || balance != 0 {
		t.Fatalf("empty card must not credit gold: %d %v", balance, err)
	}
	action, err := story.Settlement(72, []byte{1, 2, 1})
	if err != nil {
		t.Fatalf("result action rejected: %v", err)
	}
	if len(action) != 1 || action[0].ID != 72 {
		t.Fatalf("result action packets=%+v", action)
	}
	before := Session{Active: true, Normal: true, Completed: true, Loaded: true, Role: role.ID, Store: store, Gameplay: &catalog.Gameplay{}}
	if _, err = before.Settlement(69, nil); err == nil {
		t.Fatal("result scroll before the result packets must stay rejected")
	}
	if _, err = story.Settlement(69, []byte{1}); err == nil {
		t.Fatal("result scroll carries no body on the current client")
	}
}
