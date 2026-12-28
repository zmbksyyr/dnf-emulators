package admin

import (
	"context"
	"database/sql"
	"dfolauncher/gm/internal/dbx"
	"dfolauncher/gm/internal/servercompat/catalog"
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
	"dfolauncher/gm/internal/servercompat/inventory"
	"dfolauncher/gm/internal/servercompat/storage"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"

	// 注册 sqlite 驱动（fixture 用裸 sql 建库，Store 用同一驱动打开）。
	_ "modernc.org/sqlite"
)

// 这一组用例是"整条发放路径真的写对了吗"的验收门：用真实 SQLite 存档跑
// ApplyEquipmentInstanceBatch，再把存档读回来逐字节核对。
//
// 为什么非要跑真库：行内字节写得对、但服务端权威字段（BagEquipment.Refine）没写，
// 单测是看不出来的 —— 而那正是"锻了 +8、服务端却按 +0 判定"的成因。
// 装备行里的期望字节全部来自服务端实现（internal/inventory/refine.go:172-180、
// amplify.go:411-413），不是本仓库发明的数。

// refineFixtureAwarder 组装最小可发放链路：一件武器（1001）+ 一件上衣（2002）。
//
// 需要的源字段与发放路径一致（inventory/equipment.go 的 Reward）：
// [equipment type] / [rarity] / [durability]；目录的 checksum 必须与背包规则同源。
func refineFixtureAwarder(t *testing.T) *inventory.Awarder {
	t.Helper()
	rowFor := func(id uint32, kind string) map[string]any {
		return map[string]any{
			"ID": id, "Path": "equipment/test/" + strings.TrimPrefix(kind, "[") + ".equ",
			"SHA256": strings.Repeat("b", 64),
			"Fields": map[string]any{
				"[equipment type]": []map[string]any{{"type": 6, "text": kind}},
				"[rarity]":         []map[string]any{{"type": 0, "value": 2}},
				"[durability]":     []map[string]any{{"type": 0, "value": 100}},
			},
		}
	}
	raw, err := json.Marshal(map[string]any{
		"source": map[string]any{"checksum": refineTestSource},
		"rows":   []map[string]any{rowFor(1001, "[weapon]"), rowFor(2002, "[coat]")},
	})
	if err != nil {
		t.Fatal(err)
	}
	path := filepath.Join(t.TempDir(), "equipment.json")
	if err = os.WriteFile(path, raw, 0o600); err != nil {
		t.Fatal(err)
	}
	gear, err := inventory.LoadEquipmentCatalog(path, refineTestSource)
	if err != nil {
		t.Fatalf("装载测试装备目录失败：%v", err)
	}
	loot := catalog.LootCatalog{
		Source: pvf.ArchiveSnapshot{Checksum: refineTestSource},
		Items: map[uint32]catalog.LootItem{
			1001: {ID: 1001, Kind: "equipment"},
			2002: {ID: 2002, Kind: "equipment"},
		},
	}
	return &inventory.Awarder{
		Catalog: loot, Equipment: gear,
		Rules: inventory.BagRules{
			Model: "reference90-bag-v1", Source: refineTestSource,
			Slots: map[string][2]uint16{}, MissingStackLimit: 1,
			EquipmentSlots: [2]uint16{9, 64},
		},
	}
}

// refineFixtureStore 建一个与服务端同构的 SQLite 存档（一个账号 + 一个角色）。
func refineFixtureStore(t *testing.T) *storage.Store {
	t.Helper()
	path := filepath.Join(t.TempDir(), "dfolan.sqlite3")
	schema, err := os.ReadFile(filepath.Join("..", "storage", "testdata", "sqlite-schema.sql"))
	if err != nil {
		t.Fatalf("读 SQLite 夹具失败：%v", err)
	}
	raw, err := sql.Open("sqlite", dbx.SQLiteDSN(path, 5000))
	if err != nil {
		t.Fatalf("建夹具库失败：%v", err)
	}
	if _, err = raw.Exec(string(schema)); err != nil {
		raw.Close()
		t.Fatalf("应用 SQLite schema 失败：%v", err)
	}
	if _, err = raw.Exec(`INSERT INTO accounts(id,username,development_only) VALUES(1,'probe',1)`); err != nil {
		raw.Close()
		t.Fatalf("插入账号失败：%v", err)
	}
	if _, err = raw.Exec(`INSERT INTO characters(id,account_id,wire_id,name,profession,create_request,config_version,state)
 VALUES(1,1,1,'测试角色',0,?, 'pvf:test', ?)`,
		[]byte{1, 2, 3}, []byte(`{"level":1,"inventory":{"version":"ordinary-bag-v1","items":[],"equipment":[]}}`)); err != nil {
		raw.Close()
		t.Fatalf("插入角色失败：%v", err)
	}
	if err = raw.Close(); err != nil {
		t.Fatalf("关闭夹具库失败：%v", err)
	}
	store, err := storage.Open(context.Background(), storage.Config{Driver: dbx.DriverSQLite, SQLitePath: path})
	if err != nil {
		t.Fatalf("打开夹具存档失败：%v", err)
	}
	t.Cleanup(store.Close)
	return store
}

// readFixtureBag 读回角色的背包（走 GM 自己的解析路径）。
func readFixtureBag(t *testing.T, store *storage.Store, character int64) inventory.Bag {
	t.Helper()
	roles, err := store.Characters(context.Background(), 1)
	if err != nil {
		t.Fatalf("读角色失败：%v", err)
	}
	for _, role := range roles {
		if role.ID != character {
			continue
		}
		bag, err := inventory.ReadBag(role.State)
		if err != nil {
			t.Fatalf("解析背包失败：%v", err)
		}
		return bag
	}
	t.Fatalf("角色 %d 不在存档里", character)
	return inventory.Bag{}
}

// TestApplyEquipmentInstanceBatchRefineWritesStateAndRow 是锻造的端到端门：
// 发一件武器、锻造 +8，然后**从存档里**核对
//  1. 服务端权威字段 refine = 8（服务端 internal/inventory/refine.go:155-180 以它为准）；
//  2. 装备行里 record_offset（configs/refine.json = 76）那一格 = 8（服务端 setRefineLevel 的镜像）；
//  3. 强化/增幅那几格一个都没被动过。
func TestApplyEquipmentInstanceBatchRefineWritesStateAndRow(t *testing.T) {
	loadRefineRulesForTest(t)
	store := refineFixtureStore(t)
	svc := &Service{Store: store, Operator: "e2e", Awarder: refineFixtureAwarder(t)}

	out, applied, err := svc.ApplyEquipmentInstanceBatch(context.Background(), EquipmentInstanceBatchRequest{
		ID: "e2e-refine-1", Account: 1, Character: 1, Reason: "验收：锻造",
		Items: []EquipmentInstanceItem{{Template: 1001, Mode: instanceModeRefine, Level: 8}},
	})
	if err != nil {
		t.Fatalf("发放锻造装备失败：%v", err)
	}
	if !applied || len(out.Items) != 1 {
		t.Fatalf("发放结果不对：applied=%v items=%d", applied, len(out.Items))
	}
	if r := out.Items[0]; r.Mode != instanceModeRefine || r.Level != 8 || r.RefineOffset == nil || *r.RefineOffset != 76 || !r.RefineStateWritten {
		t.Fatalf("锻造回执不对：%+v", r)
	}

	bag := readFixtureBag(t, store, 1)
	if len(bag.Equipment) != 1 {
		t.Fatalf("背包装备条数 = %d，期望 1", len(bag.Equipment))
	}
	gear := bag.Equipment[0]
	if gear.Template != 1001 {
		t.Fatalf("模板 = %d，期望 1001", gear.Template)
	}
	if gear.Refine != 8 {
		t.Fatalf("服务端权威字段 refine = %d，期望 8（服务端就以它判定锻造等级）", gear.Refine)
	}
	if len(gear.Record) != 0 && gear.Record[76] != 8 {
		t.Fatalf("装备行偏移 76 = %d，期望 8", gear.Record[76])
	}
	row := inventory.EquipmentRow(gear)
	if row[76] != 8 {
		t.Fatalf("发给客户端的行里 offset 76 = %d，期望 8", row[76])
	}
	if row[10]&0x1f != 0 {
		t.Fatalf("锻造不该写强化/增幅等级那五位：%#x", row[10])
	}
	if row[19] != 0 || row[20] != 0 {
		t.Fatalf("锻造不该写次元属性：%d/%d", row[19], row[20])
	}
}

// TestApplyEquipmentInstanceBatchAmplifyWritesDerivedValue 是增幅的端到端门：
// 发一件装备、增幅 +10 力量，然后在存档里核对服务端的三个字节一起落且数值是派生的。
func TestApplyEquipmentInstanceBatchAmplifyWritesDerivedValue(t *testing.T) {
	loadRefineRulesForTest(t)
	store := refineFixtureStore(t)
	svc := &Service{Store: store, Operator: "e2e", Awarder: refineFixtureAwarder(t)}

	out, applied, err := svc.ApplyEquipmentInstanceBatch(context.Background(), EquipmentInstanceBatchRequest{
		ID: "e2e-amplify-1", Account: 1, Character: 1, Reason: "验收：增幅",
		Items: []EquipmentInstanceItem{{Template: 1001, Mode: instanceModeAmplify, Level: 10, AmplifyType: 3}},
	})
	if err != nil {
		t.Fatalf("发放增幅装备失败：%v", err)
	}
	if !applied || len(out.Items) != 1 {
		t.Fatalf("发放结果不对：applied=%v items=%d", applied, len(out.Items))
	}
	r := out.Items[0]
	if !r.AmplifyValueWritten || !r.AmplifyValueDerived || r.AmplifyValue == nil || *r.AmplifyValue != 10 {
		t.Fatalf("增幅回执应说明红字数值是按等级派生的 10：%+v", r)
	}
	// 增幅**单独**发（没给 refine_level）：回执里不能出现任何锻造字段，
	// 否则界面会把"这次没锻造"显示成"锻造 +0"。
	if r.RefineLevel != nil || r.RefineOffset != nil || r.RefineStateWritten {
		t.Fatalf("没给 refine_level 的增幅行不该出现 refine 回执字段：%+v", r)
	}

	bag := readFixtureBag(t, store, 1)
	if len(bag.Equipment) != 1 {
		t.Fatalf("背包装备条数 = %d，期望 1", len(bag.Equipment))
	}
	if bag.Equipment[0].Refine != 0 {
		t.Fatalf("没给 refine_level 时服务端权威字段 refine 必须保持 0，实际 %d", bag.Equipment[0].Refine)
	}
	row := inventory.EquipmentRow(bag.Equipment[0])
	if row[10]&0x1f != 10 || row[19] != 3 || row[20] != 10 {
		t.Fatalf("增幅字节 = 等级 %d / 属性 %d / 红字 %d，期望 10/3/10", row[10]&0x1f, row[19], row[20])
	}
	if row[76] != 0 {
		t.Fatalf("增幅不该写锻造那一格：%d", row[76])
	}
}

// TestApplyEquipmentInstanceBatchRefineRejectsNonWeapon 端到端锁定"只有武器可以锻造"：
// 整批在写库前被拒，存档里不会留下半成品。
func TestApplyEquipmentInstanceBatchRefineRejectsNonWeapon(t *testing.T) {
	loadRefineRulesForTest(t)
	store := refineFixtureStore(t)
	svc := &Service{Store: store, Operator: "e2e", Awarder: refineFixtureAwarder(t)}

	_, applied, err := svc.ApplyEquipmentInstanceBatch(context.Background(), EquipmentInstanceBatchRequest{
		ID: "e2e-refine-coat", Account: 1, Character: 1, Reason: "验收：非武器锻造",
		Items: []EquipmentInstanceItem{
			{Template: 1001, Mode: instanceModeRefine, Level: 5},
			{Template: 2002, Mode: instanceModeRefine, Level: 5},
		},
	})
	if err == nil || !strings.Contains(err.Error(), "只有武器可以锻造") {
		t.Fatalf("非武器锻造应整批拒绝，实际：applied=%v err=%v", applied, err)
	}
	if !strings.Contains(err.Error(), "第 2 行") {
		t.Fatalf("批量报错应指出是哪一行：%v", err)
	}
	bag := readFixtureBag(t, store, 1)
	if len(bag.Equipment) != 0 {
		t.Fatalf("整批被拒时不该留下任何装备，实际 %d 件", len(bag.Equipment))
	}
}

// TestApplyEquipmentInstanceBatchUIJSONShape 用**界面实际提交的 JSON 形状**跑一遍
// equipment.send.batch：确认「方式（强化/增幅）+ 正交的 refine_level」在线上就是扁平字段，
// 并且三种行（强化+锻造 / 增幅+显式锻造 0 / 纯锻造）都能落库。
// 界面侧的同一套组装逻辑由 gm.js 的 equipmentInstanceRow 负责（见 gm-ui 校验）。
func TestApplyEquipmentInstanceBatchUIJSONShape(t *testing.T) {
	loadRefineRulesForTest(t)
	store := refineFixtureStore(t)
	svc := &Service{Store: store, Operator: "e2e", Awarder: refineFixtureAwarder(t)}

	body := []byte(`{"id":"ui-shape-1","account":1,"character":1,"reason":"验收：界面形状","items":[
		{"template":1001,"refine_level":8,"instance_mode":"reinforce","level":12},
		{"template":1001,"refine_level":0,"instance_mode":"amplify","level":10,"amplify_type":3},
		{"template":1001,"refine_level":5,"instance_mode":""}]}`)
	var req EquipmentInstanceBatchRequest
	if err := json.Unmarshal(body, &req); err != nil {
		t.Fatalf("界面形状的 JSON 必须能解析：%v", err)
	}
	out, applied, err := svc.ApplyEquipmentInstanceBatch(context.Background(), req)
	if err != nil {
		t.Fatalf("界面形状的批量请求应被接受：%v", err)
	}
	if !applied || len(out.Items) != 3 {
		t.Fatalf("发放结果不对：applied=%v items=%d", applied, len(out.Items))
	}
	// 回执：锻造是正交字段，所以三行都带 refine_*；方式各自保留。
	if r := out.Items[0]; r.Mode != "reinforce" || r.Level != 12 || r.RefineLevel == nil || *r.RefineLevel != 8 {
		t.Fatalf("第 1 行回执不对：%+v", r)
	}
	if r := out.Items[1]; r.Mode != "amplify" || r.Level != 10 || r.RefineLevel == nil || *r.RefineLevel != 0 {
		t.Fatalf("第 2 行（显式锻造 0）回执不对：%+v", r)
	}
	if r := out.Items[2]; r.Mode != "" || r.RefineLevel == nil || *r.RefineLevel != 5 {
		t.Fatalf("第 3 行（纯锻造）回执不对：%+v", r)
	}

	bag := readFixtureBag(t, store, 1)
	if len(bag.Equipment) != 3 {
		t.Fatalf("背包装备条数 = %d，期望 3", len(bag.Equipment))
	}
	// 行序与请求一致（发放顺序即背包顺序）。
	first := inventory.EquipmentRow(bag.Equipment[0])
	if first[10]&0x1f != 12 || first[76] != 8 || first[19] != 0 || first[20] != 0 {
		t.Fatalf("第 1 行字节 = 强化 %d / 锻造 %d / %d %d，期望 12/8/0/0", first[10]&0x1f, first[76], first[19], first[20])
	}
	second := inventory.EquipmentRow(bag.Equipment[1])
	if second[10]&0x1f != 10 || second[19] != 3 || second[20] != 10 || second[76] != 0 {
		t.Fatalf("第 2 行字节 = 增幅 %d/%d/%d 锻造 %d，期望 10/3/10/0", second[10]&0x1f, second[19], second[20], second[76])
	}
	third := inventory.EquipmentRow(bag.Equipment[2])
	if third[76] != 5 || third[10]&0x1f != 0 || third[19] != 0 || third[20] != 0 {
		t.Fatalf("第 3 行字节 = 锻造 %d / 强化 %d / %d %d，期望 5/0/0/0", third[76], third[10]&0x1f, third[19], third[20])
	}
	for i, gear := range bag.Equipment {
		want := []byte{8, 0, 5}[i]
		if gear.Refine != want {
			t.Fatalf("第 %d 件服务端权威字段 refine = %d，期望 %d", i+1, gear.Refine, want)
		}
	}
}

// TestApplyEquipmentInstanceBatchReinforcePlusRefineWritesBoth 是业主核定那条规则的端到端门：
// 「强化锻造是可以共存的」—— 一行 instance_mode=reinforce + level=12 + refine_level=8，
// 从存档里核对**两件事都落库**：
//  1. 强化：行内偏移 10 的低五位 = 12（高三位再封装次数保留）；
//  2. 锻造：行内 record_offset（=76）= 8 且服务端权威字段 refine = 8（refine.go:155-180）；
//  3. 次元属性 19/20 一个都没被动过。
func TestApplyEquipmentInstanceBatchReinforcePlusRefineWritesBoth(t *testing.T) {
	loadRefineRulesForTest(t)
	store := refineFixtureStore(t)
	svc := &Service{Store: store, Operator: "e2e", Awarder: refineFixtureAwarder(t)}

	out, applied, err := svc.ApplyEquipmentInstanceBatch(context.Background(), EquipmentInstanceBatchRequest{
		ID: "e2e-reinforce-refine-1", Account: 1, Character: 1, Reason: "验收：强化+锻造",
		Items: []EquipmentInstanceItem{{
			Template: 1001, Mode: instanceModeReinforce, Level: 12, RefineLevel: intPtr(8),
		}},
	})
	if err != nil {
		t.Fatalf("发放强化+锻造武器失败：%v", err)
	}
	if !applied || len(out.Items) != 1 {
		t.Fatalf("发放结果不对：applied=%v items=%d", applied, len(out.Items))
	}
	if r := out.Items[0]; r.Mode != instanceModeReinforce || r.Level != 12 ||
		r.RefineLevel == nil || *r.RefineLevel != 8 || r.RefineOffset == nil || *r.RefineOffset != 76 || !r.RefineStateWritten {
		t.Fatalf("强化+锻造回执不对：%+v", r)
	}

	bag := readFixtureBag(t, store, 1)
	if len(bag.Equipment) != 1 {
		t.Fatalf("背包装备条数 = %d，期望 1", len(bag.Equipment))
	}
	gear := bag.Equipment[0]
	if gear.Refine != 8 {
		t.Fatalf("服务端权威字段 refine = %d，期望 8", gear.Refine)
	}
	row := inventory.EquipmentRow(gear)
	if row[10]&0x1f != 12 {
		t.Fatalf("record[10]&0x1f = %d，期望 12（强化等级）", row[10]&0x1f)
	}
	if row[76] != 8 {
		t.Fatalf("record[76] = %d，期望 8（锻造等级）", row[76])
	}
	if row[19] != 0 || row[20] != 0 {
		t.Fatalf("强化+锻造不该写次元属性：%d/%d", row[19], row[20])
	}
	if len(gear.Record) != 0 && (gear.Record[10]&0x1f != 12 || gear.Record[76] != 8) {
		t.Fatalf("存档里保存的记录行不对：10=%#x 76=%d", gear.Record[10], gear.Record[76])
	}
}

// TestApplyEquipmentInstanceBatchAmplifyPlusRefineWritesBoth 钉住服务端的实际规则：
// **增幅 + 锻造是允许的**（refine.go:218-236 不检查红字、amplify.go:364-384 不检查锻造）。
// 一行给 amplify + refine_level 时，三个增幅字节与锻造那一格都要落库，
// 而"强化与增幅不可共存"这条规则与锻造无关。
func TestApplyEquipmentInstanceBatchAmplifyPlusRefineWritesBoth(t *testing.T) {
	loadRefineRulesForTest(t)
	store := refineFixtureStore(t)
	svc := &Service{Store: store, Operator: "e2e", Awarder: refineFixtureAwarder(t)}

	out, applied, err := svc.ApplyEquipmentInstanceBatch(context.Background(), EquipmentInstanceBatchRequest{
		ID: "e2e-amplify-refine-1", Account: 1, Character: 1, Reason: "验收：增幅+锻造",
		Items: []EquipmentInstanceItem{{
			Template: 1001, Mode: instanceModeAmplify, Level: 10, AmplifyType: 3, RefineLevel: intPtr(8),
		}},
	})
	if err != nil {
		t.Fatalf("服务端允许增幅+锻造，GM 不该拒绝：%v", err)
	}
	if !applied || len(out.Items) != 1 {
		t.Fatalf("发放结果不对：applied=%v items=%d", applied, len(out.Items))
	}
	if r := out.Items[0]; r.Mode != instanceModeAmplify || r.Level != 10 || r.RefineLevel == nil || *r.RefineLevel != 8 || !r.RefineStateWritten {
		t.Fatalf("增幅+锻造回执不对：%+v", r)
	}

	bag := readFixtureBag(t, store, 1)
	if len(bag.Equipment) != 1 {
		t.Fatalf("背包装备条数 = %d，期望 1", len(bag.Equipment))
	}
	gear := bag.Equipment[0]
	row := inventory.EquipmentRow(gear)
	if row[10]&0x1f != 10 || row[19] != 3 || row[20] != 10 {
		t.Fatalf("增幅字节 = 等级 %d / 属性 %d / 红字 %d，期望 10/3/10", row[10]&0x1f, row[19], row[20])
	}
	if row[76] != 8 || gear.Refine != 8 {
		t.Fatalf("锻造没落库：record[76]=%d refine=%d，期望都是 8", row[76], gear.Refine)
	}
}

// TestApplyEquipmentInstanceBatchRefineOnlyWithoutMode 端到端钉住正交写法的「纯锻造」：
// instance_mode 留空 + refine_level —— 服务端权威字段与行内那一格都写，
// 强化/增幅那一格保持 0（不发 mode=refine 的旧式简写也能做到同样的事）。
func TestApplyEquipmentInstanceBatchRefineOnlyWithoutMode(t *testing.T) {
	loadRefineRulesForTest(t)
	store := refineFixtureStore(t)
	svc := &Service{Store: store, Operator: "e2e", Awarder: refineFixtureAwarder(t)}

	out, applied, err := svc.ApplyEquipmentInstanceBatch(context.Background(), EquipmentInstanceBatchRequest{
		ID: "e2e-refine-only-1", Account: 1, Character: 1, Reason: "验收：纯锻造（无方式）",
		Items: []EquipmentInstanceItem{{Template: 1001, RefineLevel: intPtr(5)}},
	})
	if err != nil {
		t.Fatalf("纯锻造发放失败：%v", err)
	}
	if !applied || len(out.Items) != 1 {
		t.Fatalf("发放结果不对：applied=%v items=%d", applied, len(out.Items))
	}
	if r := out.Items[0]; r.Mode != "" || r.RefineLevel == nil || *r.RefineLevel != 5 || !r.RefineStateWritten || r.AmplifyValueWritten {
		t.Fatalf("纯锻造回执不对：%+v", r)
	}
	bag := readFixtureBag(t, store, 1)
	row := inventory.EquipmentRow(bag.Equipment[0])
	if row[76] != 5 || bag.Equipment[0].Refine != 5 {
		t.Fatalf("纯锻造没落库：record[76]=%d refine=%d，期望都是 5", row[76], bag.Equipment[0].Refine)
	}
	if row[10]&0x1f != 0 || row[19] != 0 || row[20] != 0 {
		t.Fatalf("纯锻造不该写强化/增幅格：%#x %d %d", row[10], row[19], row[20])
	}
}

// TestApplyEquipmentInstanceBatchRejectsReinforcePlusAmplifyRow 是「增幅和强化不可以共存」的验收门。
//
// 两者共用装备行偏移 10 的低五位，而 instance_mode 只能取一个值 —— 一行**表达不了**两者共存。
// 想混装的两种写法都会被逐行拒绝，报错必须指出是第几行，且整批零残留：
//  1. 第 2 行选 reinforce 却带增幅属性（在强化行里塞增幅参数）；
//  2. 第 2 行选 amplify 却没给增幅属性（增幅那一格缺属性就落不下去）。
//
// 服务端同样不允许这种混装：强化券路径 reinforcement.go:201 直接拒绝 row[19]/[20] != 0 的装备，
// 增幅券路径 amplify_ticket.go:206-210 又要求 row[19] != 0。
func TestApplyEquipmentInstanceBatchRejectsReinforcePlusAmplifyRow(t *testing.T) {
	loadRefineRulesForTest(t)
	cases := []struct {
		name string
		row  EquipmentInstanceItem
		want string
	}{
		{"强化行带增幅属性", EquipmentInstanceItem{Template: 1001, Mode: instanceModeReinforce, Level: 12, AmplifyType: 3}, "不能带增幅类型"},
		{"增幅行缺增幅属性", EquipmentInstanceItem{Template: 1001, Mode: instanceModeAmplify, Level: 12, AmplifyType: 0}, "1 到 4"},
	}
	for _, c := range cases {
		store := refineFixtureStore(t)
		svc := &Service{Store: store, Operator: "e2e", Awarder: refineFixtureAwarder(t)}
		_, applied, err := svc.ApplyEquipmentInstanceBatch(context.Background(), EquipmentInstanceBatchRequest{
			ID: "e2e-mixed-" + c.name, Account: 1, Character: 1, Reason: "验收：强化与增幅混装",
			Items: []EquipmentInstanceItem{
				{Template: 1001, Mode: instanceModeReinforce, Level: 12, RefineLevel: intPtr(8)},
				c.row,
			},
		})
		if err == nil || !strings.Contains(err.Error(), "第 2 行") || !strings.Contains(err.Error(), c.want) {
			t.Fatalf("%s：应整批拒绝且报第 2 行含 %q，实际：applied=%v err=%v", c.name, c.want, applied, err)
		}
		if bag := readFixtureBag(t, store, 1); len(bag.Equipment) != 0 {
			t.Fatalf("%s：整批被拒时不该留下任何装备，实际 %d 件", c.name, len(bag.Equipment))
		}
	}
}

// TestApplyEquipmentInstanceBatchRefineLevelRejectsNonWeapon 端到端锁定正交字段同样只允许武器：
// 「强化 +12 且锻造 +8」的第 2 行是上衣 ⇒ 整批在写库前被拒，存档零残留。
// （服务端 internal/inventory/refine.go:226-229 / dstr 35128。）
func TestApplyEquipmentInstanceBatchRefineLevelRejectsNonWeapon(t *testing.T) {
	loadRefineRulesForTest(t)
	store := refineFixtureStore(t)
	svc := &Service{Store: store, Operator: "e2e", Awarder: refineFixtureAwarder(t)}

	_, applied, err := svc.ApplyEquipmentInstanceBatch(context.Background(), EquipmentInstanceBatchRequest{
		ID: "e2e-refine-level-coat", Account: 1, Character: 1, Reason: "验收：非武器锻造",
		Items: []EquipmentInstanceItem{
			{Template: 1001, Mode: instanceModeReinforce, Level: 12, RefineLevel: intPtr(8)},
			{Template: 2002, Mode: instanceModeReinforce, Level: 5, RefineLevel: intPtr(3)},
		},
	})
	if err == nil || !strings.Contains(err.Error(), "只有武器可以锻造") || !strings.Contains(err.Error(), "第 2 行") {
		t.Fatalf("非武器 + refine_level 应整批拒绝并报第 2 行，实际：applied=%v err=%v", applied, err)
	}
	if bag := readFixtureBag(t, store, 1); len(bag.Equipment) != 0 {
		t.Fatalf("整批被拒时不该留下任何装备，实际 %d 件", len(bag.Equipment))
	}
}

// TestApplyEquipmentInstanceBatchRefineLevelCapFromConfig 锁定上限来自服务端配置而不是代码常量：
// 把 configs/refine.json 的 max_level 改成 3 以后，refine_level=4 整批拒绝，
// refine_level=3 正常发放并落库（服务端 RefineMaxLevel() 读的是同一份配置，refine.go:86-92）。
func TestApplyEquipmentInstanceBatchRefineLevelCapFromConfig(t *testing.T) {
	loadRefineRulesForTest(t)
	gmRefineRules.MaxLevel = 3 // 模拟服主把上限校准成别的值

	store := refineFixtureStore(t)
	svc := &Service{Store: store, Operator: "e2e", Awarder: refineFixtureAwarder(t)}
	_, applied, err := svc.ApplyEquipmentInstanceBatch(context.Background(), EquipmentInstanceBatchRequest{
		ID: "e2e-refine-cap-over", Account: 1, Character: 1, Reason: "验收：超上限锻造",
		Items: []EquipmentInstanceItem{{Template: 1001, Mode: instanceModeReinforce, Level: 12, RefineLevel: intPtr(4)}},
	})
	if err == nil || !strings.Contains(err.Error(), "0 到 3") {
		t.Fatalf("配置上限 3 时 refine_level=4 应被拒并报 0 到 3，实际：applied=%v err=%v", applied, err)
	}
	if bag := readFixtureBag(t, store, 1); len(bag.Equipment) != 0 {
		t.Fatalf("被拒时不该留下任何装备，实际 %d 件", len(bag.Equipment))
	}

	out, applied, err := svc.ApplyEquipmentInstanceBatch(context.Background(), EquipmentInstanceBatchRequest{
		ID: "e2e-refine-cap-at", Account: 1, Character: 1, Reason: "验收：上限锻造",
		Items: []EquipmentInstanceItem{{Template: 1001, Mode: instanceModeReinforce, Level: 12, RefineLevel: intPtr(3)}},
	})
	if err != nil || !applied {
		t.Fatalf("配置上限 3 时 refine_level=3 应正常发放，实际：applied=%v err=%v", applied, err)
	}
	if r := out.Items[0]; r.RefineLevel == nil || *r.RefineLevel != 3 {
		t.Fatalf("回执锻造等级 = %+v，期望 3", r.RefineLevel)
	}
	bag := readFixtureBag(t, store, 1)
	row := inventory.EquipmentRow(bag.Equipment[0])
	if row[76] != 3 || bag.Equipment[0].Refine != 3 {
		t.Fatalf("按配置上限发放的锻造没落库：record[76]=%d refine=%d，期望都是 3", row[76], bag.Equipment[0].Refine)
	}
}
