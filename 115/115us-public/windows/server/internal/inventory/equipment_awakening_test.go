package inventory

import (
	"dfolan/internal/catalog"
	"dfolan/internal/catalog/pvf"
	"dfolan/internal/game/protocol"
	"encoding/binary"
	"encoding/json"
	"testing"
)

// 手工搭一张与源同形的规则表（不依赖 PVF），用来钉住判定分支。
func testAwakeningRules() *catalog.EquipmentAwakeningRules {
	rows := func(stages ...int) []catalog.EquipmentAwakeningRow {
		var out []catalog.EquipmentAwakeningRow
		for _, s := range stages {
			out = append(out, catalog.EquipmentAwakeningRow{Stage: s, Items: []catalog.EquipmentAwakeningItem{
				{Template: catalog.EquipmentAwakeningGoldTemplate, Amount: 150000},
				{Template: 10361512, Amount: 75},
			}})
		}
		return out
	}
	rates := map[int]int{0: 100, 1: 100, 2: 100, 3: 100}
	base := func(stage int, upgrades map[uint32]catalog.EquipmentAwakeningUpgrade) catalog.EquipmentAwakeningInfo {
		return catalog.EquipmentAwakeningInfo{
			Level: 115, Rarity: "rare", Stage: stage,
			Groups: []catalog.EquipmentAwakeningCostGroup{
				{Index: 1, Rows: rows(0, 1, 2, 3)},
				{Index: 2, Rows: rows(0, 1, 2, 3)},
			},
			Refunds:  []catalog.EquipmentAwakeningRow{{Stage: 0}},
			Rates:    rates,
			Upgrades: upgrades,
		}
	}
	upgrade := map[uint32]catalog.EquipmentAwakeningUpgrade{
		101001149: {Count: 1, Targets: []uint32{101001150}},
		117010253: {Count: 0},
	}
	return &catalog.EquipmentAwakeningRules{
		MaxLevel: 3,
		Infos: []catalog.EquipmentAwakeningInfo{
			base(0, upgrade), base(1, upgrade), base(2, upgrade), base(3, upgrade),
		},
	}
}

func TestPlanAwakeningAdvancesStage(t *testing.T) {
	plan, err := PlanAwakening(testAwakeningRules(), 101001149, 115, 2, 0, 0, 1, protocol.EquipmentAwakeningNoTarget)
	if err != nil {
		t.Fatalf("plan: %v", err)
	}
	if plan.Upgraded || plan.StageAfter != 1 || plan.TemplateAfter != 101001149 {
		t.Fatalf("plan = %+v", plan)
	}
	if plan.Group.Index != 1 || len(plan.Cost.Items) != 2 || plan.Rate != 100 {
		t.Fatalf("plan cost/group = %+v", plan)
	}
	if plan.Condition != 0 {
		t.Fatalf("condition = %d, want 0", plan.Condition)
	}
}

func TestPlanAwakeningRejectsForeignTargetBeforeCap(t *testing.T) {
	_, err := PlanAwakening(testAwakeningRules(), 101001149, 115, 2, 0, 0, 1, 999999)
	if RefusalOf(err) != RefusalUnsupported {
		t.Fatalf("err = %v (kind %v), want unsupported", err, RefusalOf(err))
	}
}

func TestPlanAwakeningUpgradesAtCap(t *testing.T) {
	plan, err := PlanAwakening(testAwakeningRules(), 101001149, 115, 2, 3, 3, 2, 101001150)
	if err != nil {
		t.Fatalf("plan: %v", err)
	}
	if !plan.Upgraded || plan.StageAfter != 0 || plan.TemplateAfter != 101001150 {
		t.Fatalf("plan = %+v", plan)
	}
	if plan.Group.Index != 2 {
		t.Fatalf("group = %d, want 2", plan.Group.Index)
	}
}

func TestPlanAwakeningRejectsBadUpgradeTargets(t *testing.T) {
	rules := testAwakeningRules()
	if _, err := PlanAwakening(rules, 101001149, 115, 2, 3, 3, 1, 999999); RefusalOf(err) != RefusalUnsupported {
		t.Fatalf("unknown candidate: err = %v (kind %v)", err, RefusalOf(err))
	}
	if _, err := PlanAwakening(rules, 101001149, 115, 2, 3, 3, 1, protocol.EquipmentAwakeningNoTarget); RefusalOf(err) != RefusalUnsupported {
		t.Fatalf("missing candidate: err = %v (kind %v)", err, RefusalOf(err))
	}
	// 源里候选数为 0 的模板（太初装备全是这种）必须在阶段 3 被拒。
	if _, err := PlanAwakening(rules, 117010253, 115, 2, 3, 3, 1, 101001150); RefusalOf(err) != RefusalLimit {
		t.Fatalf("zero-candidate template: err = %v (kind %v)", err, RefusalOf(err))
	}
}

func TestPlanAwakeningRejectsUnknownShape(t *testing.T) {
	rules := testAwakeningRules()
	if _, err := PlanAwakening(rules, 101001149, 115, 2, 0, 0, 7, protocol.EquipmentAwakeningNoTarget); RefusalOf(err) != RefusalMaterials {
		t.Fatalf("unknown group: err = %v (kind %v)", err, RefusalOf(err))
	}
	if _, err := PlanAwakening(rules, 101001149, 115, 2, 9, 9, 1, protocol.EquipmentAwakeningNoTarget); RefusalOf(err) != RefusalLimit {
		t.Fatalf("unknown stage: err = %v (kind %v)", err, RefusalOf(err))
	}
	if _, err := PlanAwakening(rules, 101001149, 115, 8, 0, 0, 1, protocol.EquipmentAwakeningNoTarget); RefusalOf(err) != RefusalLimit {
		t.Fatalf("unsupported rarity: err = %v (kind %v)", err, RefusalOf(err))
	}
	if _, err := PlanAwakening(nil, 101001149, 115, 2, 0, 0, 1, 0); RefusalOf(err) != RefusalUnsupported {
		t.Fatalf("missing rules: err = %v (kind %v)", err, RefusalOf(err))
	}
}

func TestPlanAwakeningRejectsNonFullRate(t *testing.T) {
	rules := testAwakeningRules()
	rules.Infos[0].Rates = map[int]int{0: 50, 1: 100, 2: 100, 3: 100}
	if _, err := PlanAwakening(rules, 101001149, 115, 2, 0, 0, 1, protocol.EquipmentAwakeningNoTarget); RefusalOf(err) != RefusalUnsupported {
		t.Fatalf("non-full rate: err = %v (kind %v)", err, RefusalOf(err))
	}
}

// testPrimerAwakeningRules 复刻实机两张成本表：`epic 2` = 普通史诗装备，
// `epic 5` = 誓约晶体。两者阶段 2 的成本完全不同，便于检验条件块的选取。
func testPrimerAwakeningRules() *catalog.EquipmentAwakeningRules {
	costRow := func(stage int, gold, material, amount uint32) catalog.EquipmentAwakeningRow {
		return catalog.EquipmentAwakeningRow{Stage: stage, Items: []catalog.EquipmentAwakeningItem{
			{Template: catalog.EquipmentAwakeningGoldTemplate, Amount: gold},
			{Template: material, Amount: amount},
		}}
	}
	block := func(condition int, rows ...catalog.EquipmentAwakeningRow) catalog.EquipmentAwakeningInfo {
		return catalog.EquipmentAwakeningInfo{
			Level: 115, Rarity: "epic", Stage: condition,
			Groups:   []catalog.EquipmentAwakeningCostGroup{{Index: 1, Rows: rows}},
			Rates:    map[int]int{2: 100, 3: 100},
			Upgrades: map[uint32]catalog.EquipmentAwakeningUpgrade{},
		}
	}
	return &catalog.EquipmentAwakeningRules{
		MaxLevel: 3,
		Infos: []catalog.EquipmentAwakeningInfo{
			block(2, costRow(2, 1000000, 10361515, 10)),
			block(catalog.EquipmentAwakeningPrimerCondition,
				costRow(2, 800000, 10415191, 100),
				costRow(3, 800000, 10415191, 100)),
		},
		Upgrades: map[uint32]catalog.EquipmentAwakeningUpgrade{
			100401592: {Count: 1, Targets: []uint32{100401596}},
		},
	}
}

// 2026-10-26 实机：晶体面板按 `[condition] ... 5` 显示 800,000 金币 + 光辉灵魂×100，
// 服务端却拿当前阶段去查普通装备的 `epic 2` 块（1,000,000 + 史诗灵魂×10）⇒
// "誓约无法调试升品，实际上还差10个SS灵魂结晶"。本测试钉住条件块与成本行的分离。
func TestPlanAwakeningPrimerUsesConditionFive(t *testing.T) {
	rules := testPrimerAwakeningRules()
	wantCost := []catalog.EquipmentAwakeningItem{
		{Template: catalog.EquipmentAwakeningGoldTemplate, Amount: 800000},
		{Template: 10415191, Amount: 100},
	}
	checkCost := func(t *testing.T, plan AwakeningPlan) {
		t.Helper()
		if len(plan.Cost.Items) != len(wantCost) {
			t.Fatalf("cost = %+v, want %+v", plan.Cost.Items, wantCost)
		}
		for i := range wantCost {
			if plan.Cost.Items[i] != wantCost[i] {
				t.Fatalf("cost[%d] = %+v, want %+v", i, plan.Cost.Items[i], wantCost[i])
			}
		}
	}

	plan, err := PlanAwakening(rules, 100401606, 115, 4, 2, catalog.EquipmentAwakeningPrimerCondition, 1, protocol.EquipmentAwakeningNoTarget)
	if err != nil {
		t.Fatalf("plan: %v", err)
	}
	if plan.Condition != catalog.EquipmentAwakeningPrimerCondition || plan.Info.Stage != catalog.EquipmentAwakeningPrimerCondition {
		t.Fatalf("selected condition = %d/%d, want 5", plan.Condition, plan.Info.Stage)
	}
	if plan.Upgraded || plan.StageAfter != 3 || plan.TemplateAfter != 100401606 {
		t.Fatalf("plan = %+v, want stage 3 with the same template", plan)
	}
	checkCost(t, plan)

	// 阶段 3 的升品同样用条件 5 的成本行；升品表本身与条件块无关。
	upgraded, err := PlanAwakening(rules, 100401592, 115, 4, 3, catalog.EquipmentAwakeningPrimerCondition, 1, 100401596)
	if err != nil {
		t.Fatalf("upgrade plan: %v", err)
	}
	if !upgraded.Upgraded || upgraded.StageAfter != 0 || upgraded.TemplateAfter != 100401596 {
		t.Fatalf("upgrade plan = %+v", upgraded)
	}
	checkCost(t, upgraded)

	// 反证：若传普通装备的条件（= 当前阶段），拿到的是另一张成本表 —— 混用正是原 bug。
	normal, err := PlanAwakening(rules, 100401606, 115, 4, 2, 2, 1, protocol.EquipmentAwakeningNoTarget)
	if err != nil {
		t.Fatalf("normal plan: %v", err)
	}
	if len(normal.Cost.Items) != 2 || normal.Cost.Items[1].Template != 10361515 {
		t.Fatalf("condition 2 cost = %+v, want the normal-equipment row", normal.Cost.Items)
	}
}

// 端到端：穿戴栏里的史诗晶体阶段 2 → 3，必须只扣条件 5 的成本（金币 800,000 +
// 10415191×100），不能碰史诗灵魂。
func TestPrepareEquipmentAwakeningPrimerChargesConditionFive(t *testing.T) {
	previous := awakeningRules
	SetEquipmentAwakeningRules(testPrimerAwakeningRules())
	t.Cleanup(func() { SetEquipmentAwakeningRules(previous) })

	gear := BagEquipment{Slot: 39, Template: 100401606, Durability: 100, Record: make([]byte, protocol.CurrentItemRecordSize)}
	binary.LittleEndian.PutUint32(gear.Record[2:], 100401606)
	gear.Record[170] = 2
	state, err := SaveBag(json.RawMessage(`{"level":115}`), Bag{Version: "ordinary-bag-v1", Gold: 1000000, Worn: []BagEquipment{gear}})
	if err != nil {
		t.Fatalf("save bag: %v", err)
	}
	service := &WearService{Catalog: &EquipmentCatalog{index: map[uint32]EquipmentDefinition{
		100401606: {
			ID: 100401606,
			Fields: map[string][]pvf.Token{
				"[minimum level]":  {{Type: 0, Value: 115}},
				"[rarity]":         {{Type: 0, Value: 4}},
				"[equipment type]": {{Type: 6, Text: "[primer]"}},
			},
		},
	}}}
	// 账号仓库里只有 100 个光辉灵魂（槽 1 = 10415191）和 5 个史诗灵魂（槽 378 = 10361515）。
	counts := json.RawMessage(`{"version":"account-materials-v1","counts":{"1":100,"378":5}}`)
	next, nextCounts, receipt, err := service.PrepareEquipmentAwakening(
		Role{State: state}, counts, "primer-awakening-1",
		protocol.EquipmentAwakeningRequest{Space: 3, Slot: 39, MaterialGroup: 1, Target: protocol.EquipmentAwakeningNoTarget})
	if err != nil {
		t.Fatalf("prepare: %v", err)
	}
	if receipt.StageBefore != 2 || receipt.StageAfter != 3 || receipt.Upgraded {
		t.Fatalf("receipt = %+v, want stage 2 -> 3", receipt)
	}
	if receipt.Gold != 200000 {
		t.Fatalf("gold after = %d, want 200000", receipt.Gold)
	}
	spent := map[uint32]uint32{}
	for _, s := range receipt.Spent {
		spent[s.Template] += s.Amount
	}
	if spent[catalog.EquipmentAwakeningGoldTemplate] != 800000 || spent[10415191] != 100 {
		t.Fatalf("spent = %+v, want 800000 gold + 100x10415191", receipt.Spent)
	}
	if _, yes := spent[10361515]; yes {
		t.Fatalf("epic souls must not be charged: %+v", receipt.Spent)
	}

	updated, err := ReadBag(next)
	if err != nil {
		t.Fatalf("read bag: %v", err)
	}
	if updated.Gold != 200000 || len(updated.Worn) != 1 || updated.Worn[0].Record[170] != 3 {
		t.Fatalf("bag = gold %d / worn %+v, want gold 200000 and stage 3", updated.Gold, updated.Worn)
	}
	materials, err := ReadAccountMaterials(nextCounts)
	if err != nil {
		t.Fatalf("read materials: %v", err)
	}
	if got := materials.Count(10415191); got != 0 {
		t.Fatalf("radiant souls left = %d, want 0", got)
	}
	if got := materials.Count(10361515); got != 5 {
		t.Fatalf("epic souls left = %d, want untouched 5", got)
	}
}

func TestConsumeBagTemplate(t *testing.T) {
	bag := Bag{Items: []BagItem{
		{Slot: 3, Template: 10361512, Amount: 100},
		{Slot: 4, Template: 10361512, Amount: 50},
		{Slot: 5, Template: 10400396, Amount: 2},
	}}
	next, taken, err := consumeBagTemplate(bag, 10361512, 120)
	if err != nil {
		t.Fatalf("consume: %v", err)
	}
	if taken != 120 {
		t.Fatalf("taken = %d, want 120", taken)
	}
	if len(next.Items) != 2 {
		t.Fatalf("items = %+v, want the first stack removed", next.Items)
	}
	if next.Items[0].Slot != 4 || next.Items[0].Amount != 30 {
		t.Fatalf("first stack = %+v, want slot 4 with 30", next.Items[0])
	}
	// 原背包不被就地改写（事务里要能整体回滚）。
	if bag.Items[0].Amount != 100 || len(bag.Items) != 3 {
		t.Fatalf("source bag mutated: %+v", bag.Items)
	}
	if _, _, err := consumeBagTemplate(bag, 10361512, 151); RefusalOf(err) != RefusalMaterials {
		t.Fatalf("short fall: err = %v (kind %v)", err, RefusalOf(err))
	}
	if _, _, err := consumeBagTemplate(bag, 999, 1); RefusalOf(err) != RefusalMaterials {
		t.Fatalf("absent template: err = %v (kind %v)", err, RefusalOf(err))
	}
}

func TestAwakeningReceiptRoundTrip(t *testing.T) {
	receipt := AwakeningReceipt{StageBefore: 0, StageAfter: 1, TemplateBefore: 101001149, TemplateAfter: 101001149,
		Spent: []AwakeningSpend{{Template: 10361512, Amount: 75, FromStorage: true}}}
	state, err := writeAwakeningReceipt(json.RawMessage(`{"level":115}`), "key-1", receipt)
	if err != nil {
		t.Fatalf("write: %v", err)
	}
	got, err := ReadAwakeningReceipt(state, "key-1")
	if err != nil {
		t.Fatalf("read: %v", err)
	}
	if got.StageAfter != 1 || got.TemplateBefore != 101001149 || len(got.Spent) != 1 || !got.Spent[0].FromStorage {
		t.Fatalf("round trip = %+v", got)
	}
	// 未知字段必须原样保留（存档向前兼容）。
	var fields map[string]json.RawMessage
	if err := json.Unmarshal(state, &fields); err != nil {
		t.Fatalf("unmarshal: %v", err)
	}
	if string(fields["level"]) != "115" {
		t.Fatalf("unrelated field lost: %s", fields["level"])
	}
	if _, err := ReadAwakeningReceipt(state, "key-2"); err == nil {
		t.Fatal("a mismatched key must not replay")
	}
}

// 升品的落库顺序 bug（2026-10-02 实机）：写反了"先改 Template 再生成行"这一步，会让实例行
// `+2` 停在旧模板、而 `BagEquipment.Template` 已是新模板 ⇒ `ValidateRecord` 从此挡住该装备的
// 每一次操作（现象："升品没有成功"，之后点都点不动）。本测试钉住自愈与"顺序正确性"。
func TestHealAwakeningRecordSyncsTemplateField(t *testing.T) {
	gear := BagEquipment{Slot: 24, Template: 100051275, Record: make([]byte, protocol.CurrentItemRecordSize)}
	binary.LittleEndian.PutUint16(gear.Record[0:], 24)
	binary.LittleEndian.PutUint32(gear.Record[2:], 100051304) // 旧模板（写坏的样子）
	gear.Record[10] = 7                                       // 强化等级之类的实例字节
	gear.Record[170] = 3                                      // 调适阶段
	if err := gear.ValidateRecord(); err == nil {
		t.Fatal("夹具必须是一致性被破坏的状态")
	}
	healed, changed := healAwakeningRecord(gear)
	if !changed {
		t.Fatal("heal must report a change")
	}
	if err := healed.ValidateRecord(); err != nil {
		t.Fatalf("healed record is still invalid: %v", err)
	}
	if got := binary.LittleEndian.Uint32(healed.Record[2:]); got != 100051275 {
		t.Fatalf("template field = %d, want 100051275", got)
	}
	if healed.Record[10] != 7 || healed.Record[170] != 3 {
		t.Fatal("heal must not touch other instance bytes")
	}
	// 已经一致 ⇒ 不改、不报告改动。
	if _, changed := healAwakeningRecord(healed); changed {
		t.Fatal("a consistent record must not be rewritten")
	}
	// 长度不对（畸形记录）⇒ 原样返回，交给 ValidateRecord 报错。
	if _, changed := healAwakeningRecord(BagEquipment{Slot: 1, Template: 7, Record: []byte{1, 2, 3}}); changed {
		t.Fatal("a malformed record must not be reported as healed")
	}
}

// EquipmentRow 生成的行 `+2` 必须等于 gear.Template —— 升品落库顺序正确性的最小回归网。
func TestEquipmentRowCarriesTemplate(t *testing.T) {
	gear := BagEquipment{Slot: 18, Template: 100211088, Record: make([]byte, protocol.CurrentItemRecordSize)}
	row := EquipmentRow(gear)
	if got := binary.LittleEndian.Uint32(row[2:]); got != 100211088 {
		t.Fatalf("row template = %d, want 100211088", got)
	}
	// 升品场景：先把 Template 换成新模板再生成行 —— 行里必须是新模板。
	gear.Template = 100211089
	row = EquipmentRow(gear)
	if got := binary.LittleEndian.Uint32(row[2:]); got != 100211089 {
		t.Fatalf("row template after upgrade = %d, want 100211089", got)
	}
}
