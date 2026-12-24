// [115US-NEW:raid-settlement] 二开新增（上游基线无此文件）
package main

import (
	"context"
	"dfolan/internal/catalog"
	"dfolan/internal/catalog/pvf"
	"dfolan/internal/database"
	"dfolan/internal/dungeon"
	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
	"dfolan/internal/legion"
	"dfolan/internal/loot"
	"dfolan/internal/raid"
	"dfolan/internal/wiretext"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

// 团本结算的触发点在 completeDungeon 里，但那条链上的普通结算部分（N31/N34/
// N35/N261、经验、任务）与本批无关且依赖极多，所以这里按 raid_reward_recovery
// 测试的同一口径，直接对 settleRaidBattleRoom 这一段做端到端：真 SQLite、
// 真事务服务、按源声明的奖励树。

func raidSettlementLoot(source pvf.ArchiveSnapshot) *loot.Service {
	return &loot.Service{
		Catalog: catalog.LootCatalog{Source: source, Items: map[uint32]catalog.LootItem{
			21: {Kind: "stackable", StackableType: "[etc]", StackLimit: 100},
			22: {Kind: "stackable", StackableType: "[etc]", StackLimit: 100},
		}},
		BagRules: inventory.BagRules{Source: source.Checksum, Slots: map[string][2]uint16{"[etc]": {68, 69}}},
	}
}

func raidSettlementRules(weekly uint32) *catalog.RaidSourceRules {
	return &catalog.RaidSourceRules{
		Header:        catalog.ScriptRecord{Path: "contents/2024/asrahanraid/etc/asrahan.etc", SHA256: "header"},
		WeeklyClears:  weekly,
		WeeklyRewards: weekly,
		Modes:         map[string][]catalog.RaidSourcePhase{"hard": {{MinimumClear: 2}}},
		Rewards: &catalog.RaidSourceRewards{
			Source: catalog.ScriptRecord{Path: "reward.etc", SHA256: "reward"},
			Modes: map[string]catalog.DelezieModeRewards{"hard": {Rewards: []catalog.DelezieRewardRow{
				{Row: 1, Kind: "party_card", Group: 0, Weight: 1, Template: 21},
				{Row: 2, Kind: "squad_item", Group: 0, Weight: 1, Template: 22},
			}}},
		},
	}
}

func raidSettlementSession(t *testing.T, rooms []uint32, minimum, weekly uint32, mode string) (*worldSession, *database.Store) {
	t.Helper()
	ctx := context.Background()
	store, err := database.Open(ctx, database.Config{Driver: database.DriverSQLite, SQLitePath: filepath.Join(t.TempDir(), "raid-settle.sqlite3")})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { store.Close() })
	account, err := store.DevelopmentAccount(ctx, "raid-settle")
	if err != nil {
		t.Fatal(err)
	}
	source := pvf.ArchiveSnapshot{Checksum: strings.Repeat("b", 64)}
	role, err := store.CreateCharacter(ctx, database.Character{AccountID: account, Name: "settle", Request: []byte{1}, ConfigVersion: source.SaveIdentity(), State: json.RawMessage(`{"level":115}`)}, 1)
	if err != nil {
		t.Fatal(err)
	}
	role.WireID = 77
	lootService := raidSettlementLoot(source)
	rules := raidSettlementRules(weekly)
	entry := catalog.RaidEntrance{Path: rules.Header.Path, MemberMax: 12, SourceRules: rules, Waiting: catalog.TownArea{TownID: 186, AreaID: 2}}
	run, err := legion.NewRaidRun(rooms, 900, minimum, 0, time.Now())
	if err != nil {
		t.Fatal(err)
	}
	w := &worldSession{
		role: role, level: 115, store: store, loot: lootService,
		dungeons:        &catalog.DungeonCatalog{Source: source},
		raidRecruitment: &protocol.RaidRecruitment{ID: 0x015d0001, State: 1},
		raidRun:         run,
		raidEntry:       &entry,
		raidMode:        mode,
	}
	return w, store
}

// raidSettlementRoom 造一个已完成领主房的会话副本会话，只用于驱动结算分支。
func raidSettlementRoom(id uint32) *dungeon.Session {
	return &dungeon.Session{
		Definition: catalog.DungeonDefinition{ID: id, Script: catalog.ScriptRecord{SHA256: "dgn"}},
		Room:       catalog.DungeonRoom{Boss: true, Map: 1},
		Loaded:     true,
		Monsters:   []protocol.DungeonMonster{{Entity: 4096, Rank: 3}},
		Dead:       map[uint16]bool{4096: true},
	}
}

func raidBagTemplates(t *testing.T, role database.Character) []uint32 {
	t.Helper()
	bag, err := inventory.ReadBag(role.State)
	if err != nil {
		t.Fatal(err)
	}
	var out []uint32
	for _, item := range bag.Items {
		out = append(out, item.Template)
	}
	return out
}

// TestRaidSettlementPaysOnlyAfterTheSourceClearCount 钉住触发点本身：
// [MINIMAL DUNGEON CLEAR COUNT]=2 时第一间房不发团本奖励，第二间才发。
func TestRaidSettlementPaysOnlyAfterTheSourceClearCount(t *testing.T) {
	rooms := []uint32{100003656, 100003657}
	w, _ := raidSettlementSession(t, rooms, 2, 1, "hard")
	now := time.Now()

	w.activeDungeon = raidSettlementRoom(100003656)
	plan, err := w.settleRaidBattleRoom(now)
	if err != nil || len(plan) != 0 {
		t.Fatalf("first room must not settle: plan=%+v err=%v", plan, err)
	}
	if len(w.raidPendingEvents) != 1 || w.raidPendingEvents[0]["kind"] != "raid_battle_room_cleared" {
		t.Fatalf("first room events: %+v", w.raidPendingEvents)
	}
	if w.raidSettled {
		t.Fatal("qualification consumed too early")
	}
	if got := raidBagTemplates(t, w.role); len(got) != 0 {
		t.Fatalf("rewards granted before the source clear count: %v", got)
	}

	w.activeDungeon = raidSettlementRoom(100003657)
	plan, err = w.settleRaidBattleRoom(now)
	if err != nil {
		t.Fatal(err)
	}
	if len(plan) != 1 || plan[0].ID != 13 || plan[0].Name != "raid_settlement_inventory" {
		t.Fatalf("settlement must push the refreshed bag: %+v", plan)
	}
	if !w.raidSettled {
		t.Fatal("qualification not marked")
	}
	var committed map[string]any
	for _, e := range w.raidPendingEvents {
		if e["kind"] == "raid_settlement_committed" {
			committed = e
		}
	}
	if committed == nil {
		t.Fatalf("no committed event: %+v", w.raidPendingEvents)
	}
	if committed["source"] != "contents/2024/asrahanraid/etc/asrahan.etc" || committed["mode"] != "hard" || committed["clears"] != uint32(2) || committed["minimum_clear"] != uint32(2) {
		t.Fatalf("committed event identity: %+v", committed)
	}
	if committed["products"] != 2 || committed["personal_rows"] != 2 {
		t.Fatalf("committed products: %+v", committed)
	}
	if got := raidBagTemplates(t, w.role); len(got) != 2 {
		t.Fatalf("bag after settlement: %v", got)
	}
}

// TestRaidSettlementQualifiesOnlyOncePerRun 防止同一场反复撞配额：资格线之后
// 再清一间房不得再发、再冻结。
func TestRaidSettlementQualifiesOnlyOncePerRun(t *testing.T) {
	rooms := []uint32{100003656, 100003657, 100003658}
	w, _ := raidSettlementSession(t, rooms, 2, 5, "hard")
	now := time.Now()
	for _, id := range []uint32{100003656, 100003657} {
		w.activeDungeon = raidSettlementRoom(id)
		if _, err := w.settleRaidBattleRoom(now); err != nil {
			t.Fatal(err)
		}
	}
	before := string(w.role.State)
	w.raidPendingEvents = nil
	w.activeDungeon = raidSettlementRoom(100003658)
	plan, err := w.settleRaidBattleRoom(now)
	if err != nil || len(plan) != 0 {
		t.Fatalf("second qualification must not settle again: plan=%+v err=%v", plan, err)
	}
	if len(w.raidPendingEvents) != 0 {
		t.Fatalf("extra events after the edge: %+v", w.raidPendingEvents)
	}
	if string(w.role.State) != before {
		t.Fatal("save mutated by a repeated settlement")
	}
}

// TestRaidSettlementWeeklyLimitIsVisible 覆盖周配额到顶：不能静默，也不能丢普通结算。
// 同一实际 run 重放是幂等取回（见 TestRaidSettlementReplaysSameRun），
// 新开一场才会再次消耗配额，即使攻坚队编号相同。
func TestRaidSettlementWeeklyLimitIsVisible(t *testing.T) {
	rooms := []uint32{100003656, 100003657}
	w, _ := raidSettlementSession(t, rooms, 2, 1, "hard")
	now := time.Now()
	for round := range 2 {
		w.raidSettled = false
		w.raidRecruitment.ID = 0x015d0001 + uint32(round)
		w.raidPendingEvents = nil
		w.raidRun, _ = legion.NewRaidRun(rooms, 900, 2, 0, now)
		for _, id := range rooms {
			w.activeDungeon = raidSettlementRoom(id)
			if _, err := w.settleRaidBattleRoom(now); err != nil {
				t.Fatal(err)
			}
		}
		if round == 0 {
			continue
		}
		var refused map[string]any
		for _, e := range w.raidPendingEvents {
			if e["kind"] == "raid_settlement_refused" {
				refused = e
			}
		}
		if refused == nil || refused["weekly_limit"] != true {
			t.Fatalf("second team must be refused by the weekly limit: %+v", w.raidPendingEvents)
		}
	}
}

// TestRaidSettlementReplaysSameRun 钉住幂等：同一实际 run 重复结算
// 不得二次抽奖、不得改动已发的件数。
func TestRaidSettlementReplaysSameRun(t *testing.T) {
	rooms := []uint32{100003656, 100003657}
	w, _ := raidSettlementSession(t, rooms, 2, 9, "hard")
	now := time.Now()
	for _, id := range rooms {
		w.activeDungeon = raidSettlementRoom(id)
		if _, err := w.settleRaidBattleRoom(now); err != nil {
			t.Fatal(err)
		}
	}
	first := raidBagTemplates(t, w.role)
	firstState := string(w.role.State)
	// 重试同一场的持久化冻结/领取链，保持实际开战对象与流水身份。
	if _, err := w.settleRaidRewards(rooms[len(rooms)-1], 2, now); err != nil {
		t.Fatal(err)
	}
	if again := raidBagTemplates(t, w.role); len(again) != len(first) {
		t.Fatalf("same run re-awarded rewards: %v -> %v", first, again)
	}
	if string(w.role.State) != firstState {
		t.Fatal("same run replay changed saved reward quantities or parcel state")
	}
}

// TestRaidSettlementBoundaryForSharedPoolSources 覆盖狄瑞吉那一类：入口只有
// CTP 奖励树（SourceRules==nil），而共享 squad_item 池的每人件数源里没有声明
// ⇒ 资格线到达时必须给出可见说明，既不静默吞掉、也不伪造发放。
func TestRaidSettlementBoundaryForSharedPoolSources(t *testing.T) {
	rooms := []uint32{100004600, 100004601}
	w, _ := raidSettlementSession(t, rooms, 2, 1, "normal")
	entry := catalog.RaidEntrance{Path: "contents/2025/delezie_of_plague/etc/delezieraid.normal.ctp", MemberMax: 12, Delezie: &catalog.DelezieRaidRules{Source: w.dungeons.Source}}
	w.raidEntry = &entry
	now := time.Now()

	w.activeDungeon = raidSettlementRoom(100004600)
	if plan, err := w.settleRaidBattleRoom(now); err != nil || len(plan) != 0 {
		t.Fatalf("first room: plan=%+v err=%v", plan, err)
	}
	w.activeDungeon = raidSettlementRoom(100004601)
	plan, err := w.settleRaidBattleRoom(now)
	if err != nil {
		t.Fatal(err)
	}
	if len(plan) != 1 || plan[0].ID != 488 || plan[0].Name != "raid_settlement_boundary" {
		t.Fatalf("boundary must be a visible NOTI488 notice: %+v", plan)
	}
	var boundary map[string]any
	for _, e := range w.raidPendingEvents {
		if e["kind"] == "raid_settlement_boundary" {
			boundary = e
		}
	}
	if boundary == nil || boundary["clears"] != uint32(2) {
		t.Fatalf("boundary event missing: %+v", w.raidPendingEvents)
	}
	// 说明文本必须真的能读出来（NOTI488 走 wiretext，客户端按全局码页解），
	// 而不是空弹窗。
	decoded, err := wiretext.Decode(plan[0].Payload[5:])
	if err != nil || !strings.Contains(decoded, "共享奖池") {
		t.Fatalf("notice text decoded=%q err=%v", decoded, err)
	}
	if got := raidBagTemplates(t, w.role); len(got) != 0 {
		t.Fatalf("boundary path must not grant anything: %v", got)
	}
}

// TestRaidSettlementBoundaryNamesTheActualSource 保证两类「发不出」的说明各说
// 各的成因：入口没有 CTP 树时不能冒充共享奖池那一类。
func TestRaidSettlementBoundaryNamesTheActualSource(t *testing.T) {
	rooms := []uint32{100003656, 100003657}
	w, _ := raidSettlementSession(t, rooms, 2, 1, "hard")
	entry := catalog.RaidEntrance{Path: "contents/unknown/etc/unknown.etc", MemberMax: 12}
	w.raidEntry = &entry
	now := time.Now()
	var plan []outboundPacket
	for _, id := range rooms {
		w.activeDungeon = raidSettlementRoom(id)
		out, err := w.settleRaidBattleRoom(now)
		if err != nil {
			t.Fatal(err)
		}
		plan = out
	}
	if len(plan) != 1 || plan[0].ID != 488 {
		t.Fatalf("expected a visible notice at the qualification edge: %+v", plan)
	}
	decoded, err := wiretext.Decode(plan[0].Payload[5:])
	if err != nil || !strings.Contains(decoded, "未解析出可发放的奖励树") || strings.Contains(decoded, "共享奖池") {
		t.Fatalf("wrong boundary reason: %q err=%v", decoded, err)
	}
	if !strings.Contains(decoded, "contents/unknown/etc/unknown.etc") {
		t.Fatalf("notice must name the source: %q", decoded)
	}
}

// TestRaidSettlementDrawsFromTheNativeRewardTree 把「结算真能按源抽到东西」
// 钉在当前内层 PVF 上：上面几项用的是夹具奖池，这一项用源自己声明的行，
// 证明触发点接上之后读得到真奖励（93/98/107/111 每个模式都要有个人池）。
func TestRaidSettlementDrawsFromTheNativeRewardTree(t *testing.T) {
	path := os.Getenv("DFO_PVF_CORE_TEST_ARCHIVE")
	if path == "" {
		t.Skip("current PVF required")
	}
	a, err := pvf.LoadArchive(pvf.Options{Path: path, MaxBytes: 1 << 30})
	if err != nil {
		t.Fatal(err)
	}
	directory, err := catalog.ImportChannelDirectory(a)
	if err != nil {
		t.Fatal(err)
	}
	entries, err := catalog.ImportRaidEntrances(a, &directory)
	if err != nil {
		t.Fatal(err)
	}
	for _, want := range []struct {
		channel uint32
		mode    string
	}{
		{93, "normal"}, {93, "hard"}, {98, "normal"}, {98, "hard"},
		{107, "normal"}, {107, "hard"}, {111, "normal"},
	} {
		entry := entries[want.channel]
		if entry.SourceRules == nil {
			t.Fatalf("channel %d has no source rules (%q)", want.channel, entry.SourceRulesError)
		}
		program, err := entry.SourceRules.Rewards.Program(want.mode)
		if err != nil {
			t.Fatalf("channel %d mode %s: %v", want.channel, want.mode, err)
		}
		drawn, err := raidDrawForTest(program)
		if err != nil {
			t.Fatalf("channel %d mode %s draw: %v", want.channel, want.mode, err)
		}
		if len(drawn.Personal) == 0 {
			t.Fatalf("channel %d mode %s: source reward program yields no personal rows", want.channel, want.mode)
		}
		if entry.SourceRules.WeeklyClears == 0 || entry.SourceRules.WeeklyRewards == 0 {
			t.Fatalf("channel %d declares no weekly limits, settlement would never pay", want.channel)
		}
		t.Logf("channel %d %s: personal=%d deferred=%d weekly=%d/%d", want.channel, want.mode, len(drawn.Personal), len(drawn.Deferred), entry.SourceRules.WeeklyClears, entry.SourceRules.WeeklyRewards)
	}
}

// raidDrawForTest 用固定中位数的随机源做一轮可重放抽取（只证奖励树可读，
// 不证具体落哪一行）。
func raidDrawForTest(program catalog.DelezieModeRewards) (raid.RaidRewardDraw, error) {
	return raid.DrawRaidPersonalRewards(program, false, func(total uint64) (uint64, error) {
		if total == 0 {
			return 0, fmt.Errorf("empty pool")
		}
		return total / 2, nil
	})
}

// TestRaidSettlementSkippedWithoutAnOpenRun 保证没开过团的普通副本完全不受影响。
func TestRaidSettlementSkippedWithoutAnOpenRun(t *testing.T) {
	rooms := []uint32{100003656, 100003657}
	w, _ := raidSettlementSession(t, rooms, 2, 1, "hard")
	w.raidRun = nil
	w.activeDungeon = raidSettlementRoom(100003656)
	plan, err := w.settleRaidBattleRoom(time.Now())
	if err != nil || len(plan) != 0 || len(w.raidPendingEvents) != 0 {
		t.Fatalf("ordinary dungeon touched by raid settlement: plan=%+v events=%+v err=%v", plan, w.raidPendingEvents, err)
	}
}

// TestRaidDrainSettlementEvents 覆盖事件通道：worldSession 自己没有 event 句柄，
// 结算事件必须被 tickRaidRun 冲走且只冲一次。
func TestRaidDrainSettlementEvents(t *testing.T) {
	w, _ := raidSettlementSession(t, []uint32{100003656}, 2, 1, "hard")
	w.noteRaidSettlement(map[string]any{"kind": "probe"})
	var seen []map[string]any
	w.raidDrainSettlementEvents(func(e map[string]any) { seen = append(seen, e) })
	if len(seen) != 1 || seen[0]["kind"] != "probe" {
		t.Fatalf("drained events: %+v", seen)
	}
	seen = nil
	w.raidDrainSettlementEvents(func(e map[string]any) { seen = append(seen, e) })
	if len(seen) != 0 {
		t.Fatalf("events replayed: %+v", seen)
	}
}
