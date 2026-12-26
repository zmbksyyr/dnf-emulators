package catalog

import (
	"path/filepath"
	"testing"
)

// These vectors come from the old 1.1.0 reward function reverse in
// 阶段六十五-报告.md, applied to the retained target PVF tables. The chosen
// quests exercise direct epic gold, imagine-level selection, non-epic
// truncation and penalty bands, gold-multiple enablement, type-0 count
// semantics, and ignore-level override.
func TestQuestRewardsMatchStage65OldServerRules(t *testing.T) {
	const source = "df06c8caaec7ebdc749e2ed907aa4db9445193a0a8f227108ee72447d63fc30d"
	root := filepath.Join("..", "..", "..", "..", "..", "末世录服务端源码", "data", "catalog")
	g, err := LoadGameplay(filepath.Join(root, "gameplay.json"), source)
	if err != nil {
		t.Skipf("target PVF gameplay fixture unavailable: %v", err)
	}
	q, err := LoadQuests(filepath.Join(root, "quests.json"))
	if err != nil {
		t.Fatal(err)
	}
	param := g.Rules["n_quest/questparameter.etc"]
	for _, tc := range []struct {
		name                     string
		quest                    uint32
		level                    byte
		job, grow                byte
		wantExperience, wantGold uint32
	}{
		{"3145 item-only epic reward leaves initial gold at zero", 3145, 1, 0, 1, 1200, 0},
		{"3146 T5 epic experience and direct T5 gold", 3146, 5, 0, 1, 5472, 216},
		{"4873 T5 difficulty G truncates once", 4873, 5, 0, 1, 136, 216},
		{"3341 imagine level16 overrides minimum level47", 3341, 47, 0, 1, 98676, 706},
		{"2631 positive gold multiple enables zero-count record", 2631, 75, 0, 1, 229139, 2419},
		{"2631 ordinary green band P80 at level diff7", 2631, 82, 0, 1, 183311, 1935},
		{"2631 ordinary grey band P30 at level diff12", 2631, 87, 0, 1, 68741, 725},
		{"8702 ignore sets T to role level; count100 enables but is not multiplier", 8702, 24, 0, 1, 7250, 1152},
		{"8702 ignore path at level29 keeps static basic penalty", 8702, 29, 0, 1, 12017, 1440},
	} {
		t.Run(tc.name, func(t *testing.T) {
			d, ok := q.Quests[tc.quest]
			if !ok {
				t.Fatalf("quest %d absent from target catalog", tc.quest)
			}
			got, err := QuestRewards(param, d, tc.level, tc.job, tc.grow, g)
			if err != nil {
				t.Fatal(err)
			}
			if got.Experience != tc.wantExperience || got.Gold != tc.wantGold {
				t.Fatalf("quest %d level %d: exp=%d gold=%d, want exp=%d gold=%d", tc.quest, tc.level, got.Experience, got.Gold, tc.wantExperience, tc.wantGold)
			}
		})
	}
}

func TestQuestRewardsStage65RejectsNonItemRewardType(t *testing.T) {
	const source = "df06c8caaec7ebdc749e2ed907aa4db9445193a0a8f227108ee72447d63fc30d"
	root := filepath.Join("..", "..", "..", "..", "..", "末世录服务端源码", "data", "catalog")
	g, err := LoadGameplay(filepath.Join(root, "gameplay.json"), source)
	if err != nil {
		t.Skipf("target PVF gameplay fixture unavailable: %v", err)
	}
	q, err := LoadQuests(filepath.Join(root, "quests.json"))
	if err != nil {
		t.Fatal(err)
	}
	// Old sub_1413F4D80 requires the top-level reward type string to be [item].
	// Quest 649 declares [slot expansion]; its attribute is owned elsewhere.
	if _, err := QuestRewards(g.Rules["n_quest/questparameter.etc"], q.Quests[649], 60, 0, 1, g); err == nil {
		t.Fatal("old reward calculator accepted a non-item top-level reward type")
	}
}

func TestQuestRewardsTask15353WithBackfilledStackableCatalog(t *testing.T) {
	const source = "df06c8caaec7ebdc749e2ed907aa4db9445193a0a8f227108ee72447d63fc30d"
	root := filepath.Join("..", "..", "..", "..", "..", "末世录服务端源码", "data", "catalog")
	built := filepath.Join("..", "..", "..", "..", "..", "服务端修复", "构建-回填-任务奖励目录-20261222", "catalog")
	g, err := LoadGameplay(filepath.Join(built, "gameplay.json"), source)
	if err != nil {
		t.Skipf("rebuilt stackable catalog unavailable: %v", err)
	}
	q, err := LoadQuests(filepath.Join(root, "quests.json"))
	if err != nil {
		t.Fatal(err)
	}
	got, err := QuestRewards(g.Rules["n_quest/questparameter.etc"], q.Quests[15353], 60, 0, 1, g)
	if err != nil {
		t.Fatal(err)
	}
	if got.Experience != 28016 || got.Gold != 0 || len(got.Items) != 1 {
		t.Fatalf("15353: exp=%d gold=%d items=%+v", got.Experience, got.Gold, got.Items)
	}
	item := got.Items[0]
	if item.Template != 10333149 || item.Amount != 3 || !item.Stackable || item.Kind != "[material expert job]" || item.StackLimit != 0 {
		t.Fatalf("15353 reward item does not match imported PVF definition: %+v", item)
	}
}
