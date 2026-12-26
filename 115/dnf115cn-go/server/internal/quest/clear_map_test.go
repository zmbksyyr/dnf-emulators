package quest

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/hex"
	"path/filepath"
	"testing"
)

// 当前客户端在剧情副本结算后立刻对 `[clear map]` 任务发 CMD33(v68 实测
// 21004a0c…)。服务端已由 OnClear→ClearMap 记账;CMD33 只在记账后确认,
// 未通关时仍拒绝,且不得重复发奖或改状态。
func TestClearMapProgressCommandConfirmsOnlyRecordedClears(t *testing.T) {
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
	d, ok := quests.Quests[3146]
	if !ok || d.Kind != "[clear map]" || len(d.ObjectiveCells) != 1 {
		t.Fatalf("quest 3146 is not a single-map clear quest in the current PVF: %+v", d)
	}
	store, err := characters.Open(filepath.Join(t.TempDir(), "clear.db"))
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
	role, err := store.Create(ctx, "ClearMap", 0, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	role.Level = 15
	if err = store.AcceptQuest(ctx, role.ID, 3146, source, 1); err != nil {
		t.Fatal(err)
	}
	session := Session{Catalog: &quests, Gameplay: &gameplay, Starter: &starter, Store: store, Role: role}
	request, _ := hex.DecodeString("21004a0c000000000000000000000000")
	if _, err = session.Handle(33, request); err == nil {
		t.Fatal("clear-map progress must stay rejected before the dungeon owner records the clear")
	}
	if err = session.ClearMap(uint32(d.ObjectiveCells[0].Value)); err != nil {
		t.Fatal(err)
	}
	packets, err := session.Handle(33, request)
	if err != nil {
		t.Fatalf("recorded clear rejected: %v", err)
	}
	for _, p := range packets {
		if p.ID == 34 || p.ID == 13 {
			t.Fatalf("progress confirmation must not grant rewards: %+v", packets)
		}
	}
	states, err := store.Quests(ctx, role.ID, source)
	if err != nil {
		t.Fatal(err)
	}
	for _, state := range states {
		if state.ID == 3146 {
			if state.Status != "accepted" || state.Remaining != 0 {
				t.Fatalf("clear-map quest state=%+v", state)
			}
			return
		}
	}
	t.Fatal("clear-map quest state missing")
}
