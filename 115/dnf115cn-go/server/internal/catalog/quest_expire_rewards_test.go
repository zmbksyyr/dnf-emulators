package catalog

import (
	"encoding/json"
	"os"
	"path/filepath"
	"reflect"
	"testing"
)

// The target PVF keeps older event reward definitions only in
// list/stackable_expire.lst and list/equipment_expire.lst. Quest reward
// templates still point at those IDs; the catalog import must resolve them
// from those two indexes instead of leaving them pending.
func TestQuestRewardsUseExpireItemIndexes(t *testing.T) {
	const source = "df06c8caaec7ebdc749e2ed907aa4db9445193a0a8f227108ee72447d63fc30d"
	root := filepath.Join("..", "..", "..", "..", "..", "末世录服务端源码", "data", "catalog")
	built := filepath.Join("..", "..", "..", "..", "..", "服务端修复", "构建-回填-任务奖励过期物品目录-20261222", "catalog")
	g, err := LoadGameplay(filepath.Join(built, "gameplay.json"), source)
	if err != nil {
		t.Skipf("rebuilt expire-item catalog unavailable: %v", err)
	}
	q, err := LoadQuests(filepath.Join(root, "quests.json"))
	if err != nil {
		t.Fatal(err)
	}
	param := g.Rules["n_quest/questparameter.etc"]

	// 20702: [reward int data] 10002123 2 10002127 1 (both stackable_expire).
	got, err := QuestRewards(param, q.Quests[20702], 20, 0, 1, g)
	if err != nil {
		t.Fatalf("quest 20702: %v", err)
	}
	if got.Experience != 0 || got.Gold != 0 || len(got.Items) != 2 {
		t.Fatalf("quest 20702 reward = %+v", got)
	}
	if got.Items[0].Template != 10002123 || got.Items[0].Amount != 2 || !got.Items[0].Stackable || got.Items[0].Kind != "[waste]" || got.Items[0].StackLimit != 1000 {
		t.Fatalf("quest 20702 item0 = %+v", got.Items[0])
	}
	if got.Items[1].Template != 10002127 || got.Items[1].Amount != 1 || !got.Items[1].Stackable || got.Items[1].Kind != "[waste]" || got.Items[1].StackLimit != 1000 {
		t.Fatalf("quest 20702 item1 = %+v", got.Items[1])
	}

	// 6748: [reward int data] 100331478 1 (equipment_expire title).
	got, err = QuestRewards(param, q.Quests[6748], 20, 0, 1, g)
	if err != nil {
		t.Fatalf("quest 6748: %v", err)
	}
	if got.Experience != 0 || got.Gold != 0 || len(got.Items) != 1 {
		t.Fatalf("quest 6748 reward = %+v", got)
	}
	item := got.Items[0]
	if item.Template != 100331478 || item.Amount != 1 || item.Stackable || item.Kind != "[title name]" || item.StackLimit != 0 {
		t.Fatalf("quest 6748 item = %+v", item)
	}

	// Only the six titlebook quest IDs that exist in no item list remain pending.
	b, err := os.ReadFile(filepath.Join(built, "quest-stackables-pending.json"))
	if err != nil {
		t.Fatal(err)
	}
	var pending []string
	if err = json.Unmarshal(b, &pending); err != nil {
		t.Fatal(err)
	}
	want := []string{
		"item 26710: absent from list/stackable.lst and list/stackable_expire.lst",
		"item 26711: absent from list/stackable.lst and list/stackable_expire.lst",
		"item 26712: absent from list/stackable.lst and list/stackable_expire.lst",
		"item 26713: absent from list/stackable.lst and list/stackable_expire.lst",
		"item 26714: absent from list/stackable.lst and list/stackable_expire.lst",
		"item 26715: absent from list/stackable.lst and list/stackable_expire.lst",
	}
	if !reflect.DeepEqual(pending, want) {
		t.Fatalf("pending = %v, want %v", pending, want)
	}
}
