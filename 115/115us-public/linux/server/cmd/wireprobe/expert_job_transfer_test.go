package main

import (
	"context"
	"dfolan/internal/catalog"
	"dfolan/internal/character"
	"dfolan/internal/database"
	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
	"dfolan/internal/quest"
	"dfolan/internal/social"
	"dfolan/internal/testfixture"
	"dfolan/internal/workflow"
	"encoding/json"
	"maps"
	"path/filepath"
	"testing"
	"time"
)

// 副职业转职闭环的端到端复现。业主 2026-10-26 反馈"还是没有副职业"，缺的不只是
// 解码：2702 的目标是纯交付 100 个 3037，而副本死亡那条重算只对 [monster reward
// item] 生效，商店买到的东西没有任何事件去核对背包 —— CommitQuestReward 的
// progress!=0 关口于是把交付本身拦死。本测试跑真实 SQLite 事务，钉住交付能落地、
// 物品被扣掉、副职业写进存档，以及四选一的互斥。

const expertJobItem uint32 = 3037

type expertJobFixture struct {
	ctx         context.Context
	store       *database.Store
	qs          *quest.Service
	fs          *workflow.QuestService
	role        database.Character
	professions catalog.Characters
}

func newExpertJobFixture(t *testing.T, amount uint32) expertJobFixture {
	t.Helper()
	ctx, cancel := context.WithTimeout(context.Background(), time.Minute)
	t.Cleanup(cancel)
	store, e := database.Open(ctx, database.Config{Driver: database.DriverSQLite, SQLitePath: filepath.Join(t.TempDir(), "expert-job.sqlite3"), MaxConnections: 2})
	if e != nil {
		t.Fatal(e)
	}
	t.Cleanup(store.Close)
	for _, migrate := range []func(context.Context) error{store.Migrate, store.MigrateCharacterEvents, store.MigrateQuestRewards} {
		if e := migrate(ctx); e != nil {
			t.Fatal(e)
		}
	}
	quests, e := catalog.LoadQuests(testfixture.CatalogPath(t, "quests"))
	if e != nil {
		t.Fatal(e)
	}
	growth, e := catalog.LoadProgression(testfixture.ProgressionPath(t))
	if e != nil {
		t.Fatal(e)
	}
	professions, e := catalog.LoadCharacters("../../configs/characters.alljobs-pilot.json")
	if e != nil {
		t.Fatal(e)
	}
	rules, e := character.LoadGrowthRules("../../configs/experience.compat90.json")
	if e != nil {
		t.Fatal(e)
	}
	loot, e := catalog.LoadLoot("../../configs/loot.next25.json")
	if e != nil {
		t.Fatal(e)
	}
	if e = loot.SupplementStackables("../../internal/catalog/testdata/item-flow.json"); e != nil {
		t.Fatal(e)
	}
	bagRules, e := inventory.LoadBagRules("../../configs/inventory.compat90.json")
	if e != nil {
		t.Fatal(e)
	}
	account, e := store.DevelopmentAccount(ctx, "expert-job-transfer")
	if e != nil {
		t.Fatal(e)
	}
	creation := make([]byte, 12)
	creation[6] = 255
	source := professions.Professions[0]
	state, e := json.Marshal(character.State{Level: 60, Experience: growth.Thresholds[58], Advancement: 1, CreationOptions: creation,
		Attributes: maps.Clone(source.InitialAttributes), InitialSkills: source.InitialSkills,
		SourcePath: source.Path, SourceSHA256: source.RawSHA256})
	if e != nil {
		t.Fatal(e)
	}
	var items []inventory.BagItem
	if amount > 0 {
		items = append(items, inventory.BagItem{Slot: 2, Template: expertJobItem, Amount: amount})
	}
	state, e = inventory.SaveBag(state, inventory.Bag{Version: "ordinary-bag-v1", Gold: 1000000, Items: items})
	if e != nil {
		t.Fatal(e)
	}
	role, e := store.CreateCharacter(ctx, database.Character{AccountID: account, Name: "ExpertJobTransfer", Profession: 0,
		ConfigVersion: quests.Source.SaveIdentity(), Request: creation, State: state}, 24)
	if e != nil {
		t.Fatal(e)
	}
	qs := &quest.Service{Store: store, Catalog: quests, Professions: professions,
		Progression: &character.ProgressionService{Store: store, Catalog: growth, Professions: professions, Rules: rules},
		Inventory:   &inventory.Awarder{Catalog: loot, Rules: bagRules}}
	return expertJobFixture{ctx: ctx, store: store, qs: qs, professions: professions,
		fs: &workflow.QuestService{Store: store, Quest: qs}, role: role}
}

func expertJobCount(t *testing.T, raw json.RawMessage) uint32 {
	t.Helper()
	bag, e := inventory.ReadBag(raw)
	if e != nil {
		t.Fatal(e)
	}
	var total uint32
	for _, item := range bag.Items {
		if item.Template == expertJobItem {
			total += item.Amount
		}
	}
	return total
}

func TestExpertJobTransferSettlesFromBag(t *testing.T) {
	f := newExpertJobFixture(t, 100)
	if _, e := f.qs.Accept(f.ctx, f.role, 2702); e != nil {
		t.Fatalf("accept 2702: %v", e)
	}
	rows, e := f.store.Characters(f.ctx, f.role.AccountID)
	if e != nil || len(rows) != 1 {
		t.Fatalf("reload role: %v rows=%d", e, len(rows))
	}
	result, e := f.fs.Finish(f.ctx, rows[0], protocol.QuestSubmitRequest{ID: 2702, RewardSelection: 65535, Option: 1})
	if e != nil {
		t.Fatalf("hand-in with a full delivery in the bag: %v", e)
	}
	if !result.Applied || result.Receipt.ExpertJob != 1 {
		t.Fatalf("receipt applied=%v expert_job=%d", result.Applied, result.Receipt.ExpertJob)
	}
	if len(result.Receipt.Consumed) != 1 || result.Receipt.Consumed[0].Template != expertJobItem || result.Receipt.Consumed[0].Amount != 100 {
		t.Fatalf("delivery not charged from the bag: %+v", result.Receipt.Consumed)
	}
	if got := expertJobCount(t, result.Role.State); got != 0 {
		t.Fatalf("the 100 delivered items are still in the bag: %d", got)
	}
	var state character.State
	if e := json.Unmarshal(result.Role.State, &state); e != nil {
		t.Fatal(e)
	}
	if state.ExpertJob != 1 {
		t.Fatalf("saved expert job = %d, want 1 (附魔师)", state.ExpertJob)
	}
	// 四选一：另一条转职链的入口必须被 [collision quest] 挡住。
	if _, e := f.qs.Accept(f.ctx, result.Role, 2708); e == nil {
		t.Fatal("a second 副职业 was accepted after 2702 completed")
	}
	// 已完成的转职任务不得重复领取。
	if _, e := f.fs.Finish(f.ctx, result.Role, protocol.QuestSubmitRequest{ID: 2702, RewardSelection: 65535, Option: 1}); e != nil {
		t.Fatalf("replaying a settled transfer: %v", e)
	}
}

// 角色页显示的副职业来自社区记录 expert_job，而那条记录是客户端发 CMD2387 时存下
// 的快照。转职结算之后不重投影，查到的就还是转职前的 0 —— 玩家视角就是"交了任务
// 却没有副职业"。这里走的就是 finishQuest 转职分支调用的那个函数。
func TestExpertJobTransferRepublishesCommunityRecord(t *testing.T) {
	f := newExpertJobFixture(t, 100)
	if _, e := f.qs.Accept(f.ctx, f.role, 2712); e != nil {
		t.Fatalf("accept 2712: %v", e)
	}
	rows, e := f.store.Characters(f.ctx, f.role.AccountID)
	if e != nil || len(rows) != 1 {
		t.Fatalf("reload role: %v rows=%d", e, len(rows))
	}
	result, e := f.fs.Finish(f.ctx, rows[0], protocol.QuestSubmitRequest{ID: 2712, RewardSelection: 65535, Option: 1})
	if e != nil {
		t.Fatalf("hand-in 2712: %v", e)
	}
	w := &worldSession{store: f.store, account: f.role.AccountID, role: rows[0], characters: &character.Service{Catalog: f.professions}}
	// CMD2387 存的是"当时"的投影：先按转职前的状态存一份， ExpertJob 必为 0。
	stale, e := w.characters.SocialCharacterInfo(rows[0])
	if e != nil {
		t.Fatal(e)
	}
	if stale.ExpertJob != 0 {
		t.Fatalf("pre-transfer record already carries %d", stale.ExpertJob)
	}
	// 社区记录按冒险团名称索引（`account_adventures.name`），代表角色挂在团里。
	_, _, _, e = w.store.CommitAdventure(f.ctx, f.role.AccountID, f.role.ID, "seed-representative", func(current database.Character, a *database.AccountAdventure) (json.RawMessage, json.RawMessage, error) {
		a.Name = "ExpertJobSquad"
		a.Data.Social = &social.Profile{RepresentativeID: current.ID, Representative: &stale}
		return current.State, json.RawMessage(`{}`), nil
	})
	if e != nil {
		t.Fatal(e)
	}
	lookup, e := f.store.SocialCharacterInfo(f.ctx, []string{"ExpertJobSquad"})
	if e != nil || len(lookup) != 1 {
		t.Fatalf("community lookup: %v rows=%d", e, len(lookup))
	}
	if lookup[0].ExpertJob != 0 {
		t.Fatalf("seeded snapshot carries %d", lookup[0].ExpertJob)
	}
	if e := w.refreshSocialRepresentative(f.ctx, result.Role, 2712); e != nil {
		t.Fatalf("refresh: %v", e)
	}
	lookup, e = f.store.SocialCharacterInfo(f.ctx, []string{"ExpertJobSquad"})
	if e != nil || len(lookup) != 1 {
		t.Fatalf("community lookup after refresh: %v rows=%d", e, len(lookup))
	}
	if lookup[0].ExpertJob != 4 {
		t.Fatalf("角色页 would still show no 副职业: expert_job=%d, want 4 (人偶师)", lookup[0].ExpertJob)
	}
}

func TestExpertJobTransferRefusedWithoutFullDelivery(t *testing.T) {
	f := newExpertJobFixture(t, 99)
	if _, e := f.qs.Accept(f.ctx, f.role, 2710); e != nil {
		t.Fatalf("accept 2710: %v", e)
	}
	rows, e := f.store.Characters(f.ctx, f.role.AccountID)
	if e != nil || len(rows) != 1 {
		t.Fatalf("reload role: %v rows=%d", e, len(rows))
	}
	result, e := f.fs.Finish(f.ctx, rows[0], protocol.QuestSubmitRequest{ID: 2710, RewardSelection: 65535, Option: 1})
	if e == nil {
		t.Fatalf("short delivery settled: %+v", result.Receipt)
	}
	if got := expertJobCount(t, rows[0].State); got != 99 {
		t.Fatalf("a refused hand-in changed the bag: %d left", got)
	}
	var state character.State
	if e := json.Unmarshal(rows[0].State, &state); e != nil {
		t.Fatal(e)
	}
	if state.ExpertJob != 0 {
		t.Fatalf("a refused hand-in still granted expert job %d", state.ExpertJob)
	}
}
