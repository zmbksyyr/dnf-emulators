package admin

import (
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
	"dfolauncher/gm/internal/servercompat/game/protocol"
	"dfolauncher/gm/internal/servercompat/inventory"
	"encoding/binary"
	"encoding/json"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"testing"
)

func intPtr(v int) *int { return &v }

// refineTestSource 是测试用装备目录的源校验和（64 位，与 NewEquipmentCatalog 的契约一致）。
const refineTestSource = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"

// newTestEquipmentCatalog 组装一份最小装备目录（写成临时 JSON 再走正式装载路径）：
// 只给 [equipment type]，用来钉住"锻造只允许武器"这条服务端规则
// （internal/inventory/refine.go:226-229）。
func newTestEquipmentCatalog(t *testing.T, kinds map[uint32]string) *inventory.EquipmentCatalog {
	t.Helper()
	type row struct {
		ID     uint32                 `json:"ID"`
		Path   string                 `json:"Path"`
		SHA256 string                 `json:"SHA256"`
		Fields map[string][]pvf.Token `json:"Fields"`
	}
	rows := make([]row, 0, len(kinds))
	for id, kind := range kinds {
		rows = append(rows, row{
			ID: id, Path: "equipment/test/" + strconv.FormatUint(uint64(id), 10) + ".equ",
			SHA256: strings.Repeat("b", 64),
			Fields: map[string][]pvf.Token{"[equipment type]": {{Type: 6, Text: kind}}},
		})
	}
	raw, err := json.Marshal(map[string]any{
		"source": map[string]any{"checksum": refineTestSource},
		"rows":   rows,
	})
	if err != nil {
		t.Fatal(err)
	}
	path := filepath.Join(t.TempDir(), "equipment.json")
	if err = os.WriteFile(path, raw, 0o600); err != nil {
		t.Fatal(err)
	}
	c, err := inventory.LoadEquipmentCatalog(path, refineTestSource)
	if err != nil {
		t.Fatalf("构造测试装备目录失败：%v", err)
	}
	return c
}

// loadRefineRulesForTest 装载一份与服务器 configs/refine.json 同形的锻造规则
// （max_level 8、record_offset 76；服务端 internal/inventory/refine.go:36-53 + configs/refine.json）。
// 每条用例结束后恢复"未装载"，免得用例之间互相影响。
func loadRefineRulesForTest(t *testing.T) {
	t.Helper()
	previous := gmRefineRules
	t.Cleanup(func() { gmRefineRules = previous })
	path := filepath.Join(t.TempDir(), "refine.json")
	body := `{"version":1,"max_level":8,"record_offset":76}`
	if err := os.WriteFile(path, []byte(body), 0o600); err != nil {
		t.Fatal(err)
	}
	if err := LoadRefineRules(path); err != nil {
		t.Fatalf("装载锻造规则失败：%v", err)
	}
	if got := RefineMaxLevel(); got != 8 {
		t.Fatalf("上限 = %d，期望 8", got)
	}
	if got := RefineRecordOffset(); got != 76 {
		t.Fatalf("行内偏移 = %d，期望 76（服务端 configs/refine.json 的 record_offset）", got)
	}
}

// TestApplyEquipmentInstanceRecordReinforcementPreservesIdentity 锁定强化只动等级格。
func TestApplyEquipmentInstanceRecordReinforcementPreservesIdentity(t *testing.T) {
	record := make([]byte, protocol.CurrentItemRecordSize)
	record[10] = 0x60

	updated, err := applyEquipmentInstanceRecord(record, 42, 1001, EquipmentInstanceItem{
		Template: 1001, Mode: "reinforce", Level: 12,
	}, nil)
	if err != nil {
		t.Fatal(err)
	}
	if got := binary.LittleEndian.Uint16(updated[0:2]); got != 42 {
		t.Fatalf("slot = %d, want 42", got)
	}
	if got := binary.LittleEndian.Uint32(updated[2:6]); got != 1001 {
		t.Fatalf("template = %d, want 1001", got)
	}
	if got := updated[10]; got != 0x6c {
		t.Fatalf("level byte = %#x, want %#x", got, 0x6c)
	}
	if updated[19] != 0 || updated[20] != 0 {
		t.Fatalf("reinforcement unexpectedly wrote amplification fields: %d/%d", updated[19], updated[20])
	}
}

// TestApplyEquipmentInstanceRecordAmplifyWritesDerivedValue 锁定增幅的写法：
// 属性写偏移 19、红字数值写偏移 20（**按等级派生**）、等级写偏移 10 低五位，
// 并且不碰锻造那一格。
//
// 服务端依据：internal/inventory/amplify.go:411-413（类型/数值/等级一起落）、
// :303-313（非纯净书 redValue == value == 等级）、:19-27（偏移语义）。
func TestApplyEquipmentInstanceRecordAmplifyWritesDerivedValue(t *testing.T) {
	loadRefineRulesForTest(t)
	record := make([]byte, protocol.CurrentItemRecordSize)
	record[10] = 0x60 // 高三位 = 再封装次数 3，必须保留
	record[76] = 7    // 锻造那一格（另一个系统，增幅绝不能动）

	updated, err := applyEquipmentInstanceRecord(record, 42, 1001, EquipmentInstanceItem{
		Template: 1001, Mode: "amplify", Level: 10, AmplifyType: 3,
	}, nil)
	if err != nil {
		t.Fatal(err)
	}
	if got := updated[10]; got != 0x6a {
		t.Fatalf("等级字节 = %#x，期望 0x6a（再封装 3 + 等级 10）", got)
	}
	if updated[19] != 3 {
		t.Fatalf("offset19 增幅属性 = %d，期望 3（力量）", updated[19])
	}
	if updated[20] != 10 {
		t.Fatalf("offset20 红字数值 = %d，期望 10（服务端「摇值即等级」：amplify.go:303-313）", updated[20])
	}
	if updated[76] != 7 {
		t.Fatalf("增幅改写了锻造那一格：%d，期望 7", updated[76])
	}
}

// TestApplyEquipmentInstanceRecordAmplifyPureLevelZero 锁定纯净增幅书那种状态：
// 等级 0 ⇒ 红字数值也是 0（客户端按"没有次元属性数值"渲染），不是我们编出来的数。
func TestApplyEquipmentInstanceRecordAmplifyPureLevelZero(t *testing.T) {
	loadRefineRulesForTest(t)
	updated, err := applyEquipmentInstanceRecord(make([]byte, protocol.CurrentItemRecordSize), 42, 1001, EquipmentInstanceItem{
		Template: 1001, Mode: "amplify", Level: 0, AmplifyType: 2,
	}, nil)
	if err != nil {
		t.Fatal(err)
	}
	if updated[10]&0x1f != 0 || updated[19] != 2 || updated[20] != 0 {
		t.Fatalf("纯净增幅的字节 = 等级 %d/类型 %d/数值 %d，期望 0/2/0",
			updated[10]&0x1f, updated[19], updated[20])
	}
}

// TestApplyEquipmentInstanceRecordAmplificationExplicitValue 锁定显式给出的红字数值优先
// （复刻"书摇 5、后来升到 +12"的装备只能走这条路，见 amplifyValueForLevel 的注释）。
func TestApplyEquipmentInstanceRecordAmplificationExplicitValue(t *testing.T) {
	loadRefineRulesForTest(t)
	updated, err := applyEquipmentInstanceRecord(make([]byte, protocol.CurrentItemRecordSize), 42, 1001, EquipmentInstanceItem{
		Template: 1001, Mode: "amplify", Level: 10, AmplifyType: 4, AmplifyValue: intPtr(200),
	}, nil)
	if err != nil {
		t.Fatal(err)
	}
	if updated[19] != 4 || updated[20] != 200 {
		t.Fatalf("record fields = type %d/value %d, want 4/200", updated[19], updated[20])
	}

	// 显式 0 也是"给了值"：必须真的写 0，并且回执能区分它与"派生"。
	record := make([]byte, protocol.CurrentItemRecordSize)
	record[20] = 9
	updated, err = applyEquipmentInstanceRecord(record, 42, 1001, EquipmentInstanceItem{
		Template: 1001, Mode: "amplify", Level: 10, AmplifyType: 1, AmplifyValue: intPtr(0),
	}, nil)
	if err != nil {
		t.Fatal(err)
	}
	if updated[20] != 0 {
		t.Fatalf("显式 0 应写入偏移 20，实际 %d", updated[20])
	}
}

// TestApplyEquipmentInstanceRecordReinforcePlusRefine 锁定业主核定的一条：
// 「强化锻造是可以共存的」—— 一行 instance_mode=reinforce + level=12 + refine_level=8
// 必须**同时**写出强化等级（偏移 10 低五位）与锻造等级（record_offset），
// 且不碰次元属性（19/20），高三位（再封装次数）保留。
//
// 服务端依据：强化只写 row[10]（internal/inventory/amplify.go:25-43 的 setAmplifyLevel、
// reinforcement_gold_apply.go:277），锻造只写 row[offset] 与 BagEquipment.Refine
// （internal/inventory/refine.go:172-180）—— 两个格子不重叠，服务端也从不拒绝这种组合
// （refine.go:218-236 的校验里没有任何与强化/增幅互斥的分支）。
func TestApplyEquipmentInstanceRecordReinforcePlusRefine(t *testing.T) {
	loadRefineRulesForTest(t)
	gear := newTestEquipmentCatalog(t, map[uint32]string{1001: "[weapon]"})
	record := make([]byte, protocol.CurrentItemRecordSize)
	record[10] = 0x60 // 高三位 = 再封装次数 3，必须保留

	updated, err := applyEquipmentInstanceRecord(record, 42, 1001, EquipmentInstanceItem{
		Template: 1001, Mode: instanceModeReinforce, Level: 12, RefineLevel: intPtr(8),
	}, gear)
	if err != nil {
		t.Fatal(err)
	}
	if updated[10] != 0x6c {
		t.Fatalf("强化等级字节 = %#x，期望 0x6c（再封装 3 + 强化 12）", updated[10])
	}
	if got := updated[10] & 0x1f; got != 12 {
		t.Fatalf("record[10]&0x1f = %d，期望 12", got)
	}
	if updated[76] != 8 {
		t.Fatalf("record[76] = %d，期望 8（服务端 configs/refine.json 的 record_offset）", updated[76])
	}
	if updated[19] != 0 || updated[20] != 0 {
		t.Fatalf("强化+锻造不该写次元属性：19=%d 20=%d", updated[19], updated[20])
	}
	// 除身份头（0..5）、强化等级格（10）与锻造格（76）外，一个字节都不许动。
	for i := range record {
		if i == 10 || i == 76 || i <= 5 {
			continue
		}
		if updated[i] != record[i] {
			t.Fatalf("强化+锻造改写了无关字节 offset %d：%d → %d", i, record[i], updated[i])
		}
	}
}

// TestApplyEquipmentInstanceRecordAmplifyPlusRefine 锁定**增幅 + 锻造**也是服务端允许的组合。
//
// 取证（两台写入路径互不检查对方）：
//   - internal/inventory/refine.go:218-236（ApplyRefine 的全部校验）：只看「是不是装备、
//     是不是武器、有没有到上限」，不看红字（偏移 19/20），也不看强化等级；
//   - internal/inventory/amplify.go:364-384（ApplyAmplifyGrimoire 的全部前置校验）：只看目标是不是装备、
//     纯净书要求「无红字 + 0 强化」、黄金书不能选同一属性 —— 里面没有任何 refine 判定；
//   - 唯一提到「相邻系统」的是强化**券**路径 reinforcement.go:201（row[19]/[20] != 0 即拒绝），
//     那是强化券，与锻造无关。
//
// 所以 GM 也允许：一行同时给 amplify 与 refine_level 时，19/20/10 与 76 一起写。
func TestApplyEquipmentInstanceRecordAmplifyPlusRefine(t *testing.T) {
	loadRefineRulesForTest(t)
	gear := newTestEquipmentCatalog(t, map[uint32]string{1001: "[weapon]"})
	record := make([]byte, protocol.CurrentItemRecordSize)
	record[10] = 0x40 // 再封装 2 次

	updated, err := applyEquipmentInstanceRecord(record, 42, 1001, EquipmentInstanceItem{
		Template: 1001, Mode: instanceModeAmplify, Level: 10, AmplifyType: 3, RefineLevel: intPtr(8),
	}, gear)
	if err != nil {
		t.Fatalf("服务端允许增幅 + 锻造（refine.go 不检查红字、amplify.go 不检查锻造），GM 不该拒绝：%v", err)
	}
	if updated[10] != 0x4a {
		t.Fatalf("等级字节 = %#x，期望 0x4a（再封装 2 + 增幅 10）", updated[10])
	}
	if updated[19] != 3 || updated[20] != 10 {
		t.Fatalf("增幅字段 = 属性 %d / 红字 %d，期望 3/10", updated[19], updated[20])
	}
	if updated[76] != 8 {
		t.Fatalf("record[76] = %d，期望 8（增幅与锻造各写各的格子）", updated[76])
	}
}

// TestApplyEquipmentInstanceRecordRefineOnlyWithoutMode 锁定正交写法下的「纯锻造」：
// instance_mode 留空（不写强化/增幅那一格）+ refine_level，只动锻造那一格。
// 这是界面上「方式=不加工、锻造=8」那一行，也是 instance_mode=refine 简写的新式等价写法。
func TestApplyEquipmentInstanceRecordRefineOnlyWithoutMode(t *testing.T) {
	loadRefineRulesForTest(t)
	gear := newTestEquipmentCatalog(t, map[uint32]string{1001: "[weapon]"})
	record := make([]byte, protocol.CurrentItemRecordSize)
	record[10] = 0x60 // 既有强化等级 + 再封装次数：纯锻造一行都不许动它们
	record[19] = 3
	record[20] = 6

	updated, err := applyEquipmentInstanceRecord(record, 42, 1001, EquipmentInstanceItem{
		Template: 1001, RefineLevel: intPtr(5),
	}, gear)
	if err != nil {
		t.Fatal(err)
	}
	if updated[76] != 5 {
		t.Fatalf("record[76] = %d，期望 5", updated[76])
	}
	if updated[10] != 0x60 || updated[19] != 3 || updated[20] != 6 {
		t.Fatalf("纯锻造不该动 10/19/20：%#x %d %d", updated[10], updated[19], updated[20])
	}
}

// TestApplyEquipmentInstanceRecordRefine 用服务端自己的写法钉住锻造产生的字节：
// 只写行内偏移（record_offset，服务端 configs/refine.json = 76）那一格，
// **不碰** 偏移 10 的低五位、19、20（那是强化/增幅的）。
//
// 服务端依据：internal/inventory/refine.go:172-180（setRefineLevel 只写 row[offset]）
// 与 :155-169（读等级优先用 BagEquipment.Refine）；字节级期望取自
// internal/inventory/refine_test.go:90-125 的用例（写入后 row[off] == 等级）。
func TestApplyEquipmentInstanceRecordRefine(t *testing.T) {
	loadRefineRulesForTest(t)
	gear := newTestEquipmentCatalog(t, map[uint32]string{1001: "[weapon]"})

	record := make([]byte, protocol.CurrentItemRecordSize)
	record[10] = 0x60 // 强化/增幅等级 + 再封装次数
	record[19] = 3
	record[20] = 6

	updated, err := applyEquipmentInstanceRecord(record, 42, 1001, EquipmentInstanceItem{
		Template: 1001, Mode: instanceModeRefine, Level: 8,
	}, gear)
	if err != nil {
		t.Fatal(err)
	}
	if updated[76] != 8 {
		t.Fatalf("锻造等级写入偏移 %d = %d，期望 8", RefineRecordOffset(), updated[76])
	}
	// 服务端用例的另外三条：等级那一格与服务端状态必须一致、且别动兄弟字段。
	if updated[10] != 0x60 || updated[19] != 3 || updated[20] != 6 {
		t.Fatalf("锻造改写了强化/增幅字段：10=%#x 19=%d 20=%d", updated[10], updated[19], updated[20])
	}
	// 只写等级那一格：别的字节一个都不许变（0..5 是槽位与模板，本来就按身份头写）。
	for i := range record {
		if i == 76 || i <= 5 {
			continue
		}
		if updated[i] != record[i] {
			t.Fatalf("锻造改动了无关字节 offset %d：%d → %d", i, record[i], updated[i])
		}
	}
}

// TestApplyEquipmentInstanceRecordRefineRejectsNonWeapon 锁定"只有武器可以锻造"：
// 服务端 internal/inventory/refine.go:226-229（dstr 35128）。目录缺失也必须拒绝。
func TestApplyEquipmentInstanceRecordRefineRejectsNonWeapon(t *testing.T) {
	loadRefineRulesForTest(t)
	catalog := newTestEquipmentCatalog(t, map[uint32]string{1001: "[weapon]", 2002: "[coat]"})

	if _, err := applyEquipmentInstanceRecord(make([]byte, protocol.CurrentItemRecordSize), 42, 2002, EquipmentInstanceItem{
		Template: 2002, Mode: instanceModeRefine, Level: 3,
	}, catalog); err == nil || !strings.Contains(err.Error(), "只有武器可以锻造") {
		t.Fatalf("非武器锻造应被拒绝，实际：%v", err)
	}
	if _, err := applyEquipmentInstanceRecord(make([]byte, protocol.CurrentItemRecordSize), 42, 3003, EquipmentInstanceItem{
		Template: 3003, Mode: instanceModeRefine, Level: 3,
	}, newTestEquipmentCatalog(t, map[uint32]string{1001: "[weapon]"})); err == nil {
		t.Fatal("目录里没有这件装备时应拒绝锻造")
	}
	if _, err := applyEquipmentInstanceRecord(make([]byte, protocol.CurrentItemRecordSize), 42, 1001, EquipmentInstanceItem{
		Template: 1001, Mode: instanceModeRefine, Level: 3,
	}, nil); err == nil || !strings.Contains(err.Error(), "装备目录未加载") {
		t.Fatalf("装备目录未加载时应拒绝锻造，实际：%v", err)
	}
}

// TestRefineRecordOffsetOutOfRangeWritesStateOnly 锁定与服务端 RefineRecordOffset() 的同语义：
// 配置里的 record_offset 越界 ⇒ 行内那一格没有写入者（只写服务端权威状态字段）。
func TestRefineRecordOffsetOutOfRangeWritesStateOnly(t *testing.T) {
	loadRefineRulesForTest(t)
	gmRefineRules.RecordOffset = protocol.CurrentItemRecordSize // 越界

	if got := RefineRecordOffset(); got != -1 {
		t.Fatalf("越界偏移应返回 -1，实际 %d", got)
	}
	record := make([]byte, protocol.CurrentItemRecordSize)
	updated, err := applyEquipmentInstanceRecord(record, 42, 1001, EquipmentInstanceItem{
		Template: 1001, Mode: instanceModeRefine, Level: 5,
	}, newTestEquipmentCatalog(t, map[uint32]string{1001: "[weapon]"}))
	if err != nil {
		t.Fatal(err)
	}
	for i := range record {
		if i <= 5 {
			continue // 槽位与模板按身份头写，属于预期
		}
		if updated[i] != 0 {
			t.Fatalf("偏移越界时不该写任何行内字节，offset %d = %d", i, updated[i])
		}
	}
	receipt := newInstanceReceipt("g1", 42, EquipmentInstanceItem{Template: 1001, Mode: instanceModeRefine, Level: 5})
	if receipt.RefineOffset == nil || *receipt.RefineOffset != -1 || !receipt.RefineStateWritten {
		t.Fatalf("回执应说明「只写了状态字段」：%+v", receipt)
	}
}

// TestNewInstanceReceiptRefine 锁定锻造回执：偏移、状态字段都如实回执。
func TestNewInstanceReceiptRefine(t *testing.T) {
	loadRefineRulesForTest(t)
	r := newInstanceReceipt("g1", 42, EquipmentInstanceItem{Template: 1001, Mode: instanceModeRefine, Level: 8})
	if r.RefineOffset == nil || *r.RefineOffset != 76 || !r.RefineStateWritten {
		t.Fatalf("锻造回执 = %+v，期望 offset 76 且写了状态字段", r)
	}
	if r.AmplifyValueWritten || r.AmplifyValue != nil || r.AmplifyValueDerived {
		t.Fatalf("锻造回执不该有红字数值：%+v", r)
	}
}

// TestValidateEquipmentInstanceItem 锁定逐行校验：原有的等级/属性范围一个不少，
// 并且新增"模式与参数必须自洽"的检查（传错参数宁可报错，不静默丢弃）。
func TestValidateEquipmentInstanceItem(t *testing.T) {
	loadRefineRulesForTest(t)
	cases := []struct {
		name string
		item EquipmentInstanceItem
		want string // 期望报错里出现的关键字；空串表示应当通过
	}{
		{"强化 12 合法", EquipmentInstanceItem{Template: 1001, Mode: "reinforce", Level: 12}, ""},
		{"强化 0 合法", EquipmentInstanceItem{Template: 1001, Mode: "reinforce", Level: 0}, ""},
		{"强化 31 合法", EquipmentInstanceItem{Template: 1001, Mode: "reinforce", Level: 31}, ""},
		{"强化 32 越界", EquipmentInstanceItem{Template: 1001, Mode: "reinforce", Level: 32}, "0 到 31"},
		{"增幅 10 力量（红字数值自动派生）合法", EquipmentInstanceItem{Template: 1001, Mode: "amplify", Level: 10, AmplifyType: 3}, ""},
		{"增幅属性 0 非法", EquipmentInstanceItem{Template: 1001, Mode: "amplify", Level: 10, AmplifyType: 0}, "1 到 4"},
		{"增幅属性 5 非法", EquipmentInstanceItem{Template: 1001, Mode: "amplify", Level: 10, AmplifyType: 5}, "1 到 4"},
		{"增幅等级 32 越界", EquipmentInstanceItem{Template: 1001, Mode: "amplify", Level: 32, AmplifyType: 3}, "0 到 31"},
		{"锻造 0 合法", EquipmentInstanceItem{Template: 1001, Mode: instanceModeRefine, Level: 0}, ""},
		{"锻造 8 合法（上限）", EquipmentInstanceItem{Template: 1001, Mode: instanceModeRefine, Level: 8}, ""},
		{"锻造 9 越界", EquipmentInstanceItem{Template: 1001, Mode: instanceModeRefine, Level: 9}, "0 到 8"},
		{"锻造带增幅属性", EquipmentInstanceItem{Template: 1001, Mode: instanceModeRefine, Level: 3, AmplifyType: 3}, "锻造，不能带增幅类型"},
		{"锻造带红字数值", EquipmentInstanceItem{Template: 1001, Mode: instanceModeRefine, Level: 3, AmplifyValue: intPtr(5)}, "锻造，不能带红字数值"},
		// ★ 正交字段 refine_level（业主核定：强化与锻造可以共存）。
		{"强化 12 且锻造 8 合法", EquipmentInstanceItem{Template: 1001, Mode: "reinforce", Level: 12, RefineLevel: intPtr(8)}, ""},
		{"增幅 10 且锻造 8 合法（服务端允许）", EquipmentInstanceItem{Template: 1001, Mode: "amplify", Level: 10, AmplifyType: 3, RefineLevel: intPtr(8)}, ""},
		{"纯锻造（无方式）合法", EquipmentInstanceItem{Template: 1001, RefineLevel: intPtr(5)}, ""},
		{"纯锻造 +0 合法（显式给 0）", EquipmentInstanceItem{Template: 1001, RefineLevel: intPtr(0)}, ""},
		{"无方式且无锻造", EquipmentInstanceItem{Template: 1001, Level: 1}, "实例类型无效"},
		{"无方式却带 level", EquipmentInstanceItem{Template: 1001, Level: 1, RefineLevel: intPtr(5)}, "不能带 level"},
		{"强化 + 锻造 9 越界", EquipmentInstanceItem{Template: 1001, Mode: "reinforce", Level: 12, RefineLevel: intPtr(9)}, "0 到 8"},
		{"增幅 + 锻造 -1 越界", EquipmentInstanceItem{Template: 1001, Mode: "amplify", Level: 10, AmplifyType: 1, RefineLevel: intPtr(-1)}, "0 到 8"},
		{"纯锻造带增幅属性", EquipmentInstanceItem{Template: 1001, RefineLevel: intPtr(5), AmplifyType: 2}, "不能带增幅类型"},
		{"refine 简写又给 refine_level", EquipmentInstanceItem{Template: 1001, Mode: instanceModeRefine, Level: 3, RefineLevel: intPtr(3)}, "不要再给 refine_level"},
		// 强化与增幅共用偏移 10 的低五位、instance_mode 只有一个值 ⇒ 一行表达不了两者；
		// 下面两条是仅有的两种混装写法，都必须被逐行拒绝（见 validateEquipmentInstanceItem 注释）。
		{"选强化却带增幅属性（想混装）", EquipmentInstanceItem{Template: 1001, Mode: "reinforce", Level: 12, AmplifyType: 3}, "强化，不能带增幅类型"},
		{"选增幅却没有增幅属性（想混装）", EquipmentInstanceItem{Template: 1001, Mode: "amplify", Level: 10, AmplifyType: 0}, "1 到 4"},
		{"模板为 0", EquipmentInstanceItem{Mode: "reinforce", Level: 1}, "模板无效"},
		{"模式缺失", EquipmentInstanceItem{Template: 1001, Level: 1}, "实例类型无效"},
		{"模式写错", EquipmentInstanceItem{Template: 1001, Mode: "forge", Level: 1}, "实例类型无效"},
		{"强化带增幅属性", EquipmentInstanceItem{Template: 1001, Mode: "reinforce", Level: 1, AmplifyType: 3}, "强化，不能带增幅类型"},
		{"强化带红字数值", EquipmentInstanceItem{Template: 1001, Mode: "reinforce", Level: 1, AmplifyValue: intPtr(5)}, "强化，不能带红字数值"},
		{"红字数值 256 越界", EquipmentInstanceItem{Template: 1001, Mode: "amplify", Level: 1, AmplifyType: 1, AmplifyValue: intPtr(256)}, "0 到 255"},
		{"红字数值为负", EquipmentInstanceItem{Template: 1001, Mode: "amplify", Level: 1, AmplifyType: 1, AmplifyValue: intPtr(-1)}, "0 到 255"},
		{"红字数值 0 合法（显式给）", EquipmentInstanceItem{Template: 1001, Mode: "amplify", Level: 1, AmplifyType: 1, AmplifyValue: intPtr(0)}, ""},
	}
	for _, c := range cases {
		err := validateEquipmentInstanceItem(0, c.item)
		if c.want == "" {
			if err != nil {
				t.Errorf("%s：期望通过，实际报错 %v", c.name, err)
			}
			continue
		}
		if err == nil {
			t.Errorf("%s：期望报错含 %q，实际通过", c.name, c.want)
			continue
		}
		if !strings.Contains(err.Error(), c.want) {
			t.Errorf("%s：报错 %q 不含 %q", c.name, err.Error(), c.want)
		}
	}
}

// TestValidateEquipmentInstanceItemRefineWithoutRules 锁定"规则缺失 ⇒ 拒绝锻造"：
// 猜一个上限等于把装备写成服务端不认的状态（服务端同样在规则缺失时整体拒绝锻造）。
func TestValidateEquipmentInstanceItemRefineWithoutRules(t *testing.T) {
	previous := gmRefineRules
	gmRefineRules = nil
	t.Cleanup(func() { gmRefineRules = previous })

	err := validateEquipmentInstanceItem(0, EquipmentInstanceItem{Template: 1001, Mode: instanceModeRefine, Level: 0})
	if err == nil || !strings.Contains(err.Error(), "refine.json 未装载") {
		t.Fatalf("规则未装载时必须拒绝锻造，实际：%v", err)
	}
	if !RefineRulesLoaded() {
		// 只是提醒：这条用例的前提就是"没装载"。
		t.Log("锻造规则处于未装载状态，符合用例前提")
	}
}

// TestValidateEquipmentInstanceItemRefineLevelCapComesFromConfig 锁定「上限来自服务端配置、从不写死」：
// 把 configs/refine.json 的 max_level 改成别的值，正交字段 refine_level 的接受范围必须跟着变
// （服务端 RefineMaxLevel() 同样是从配置读的，internal/inventory/refine.go:86-92）。
func TestValidateEquipmentInstanceItemRefineLevelCapComesFromConfig(t *testing.T) {
	loadRefineRulesForTest(t)
	// 本服配置是 8：9 必须被拒。
	if err := validateEquipmentInstanceItem(0, EquipmentInstanceItem{Template: 1001, Mode: "reinforce", Level: 12, RefineLevel: intPtr(9)}); err == nil {
		t.Fatal("上限 8 时 refine_level=9 应被拒绝")
	}
	// 把配置改成 3（模拟服主实机校准）：4 必须被拒、3 必须通过 —— 说明上限不是代码里写死的 8。
	gmRefineRules.MaxLevel = 3
	if err := validateEquipmentInstanceItem(0, EquipmentInstanceItem{Template: 1001, Mode: "reinforce", Level: 12, RefineLevel: intPtr(4)}); err == nil || !strings.Contains(err.Error(), "0 到 3") {
		t.Fatalf("配置上限改成 3 后 refine_level=4 应被拒绝并报 0 到 3，实际：%v", err)
	}
	if err := validateEquipmentInstanceItem(0, EquipmentInstanceItem{Template: 1001, Mode: "reinforce", Level: 12, RefineLevel: intPtr(3)}); err != nil {
		t.Fatalf("配置上限 3 时 refine_level=3 应通过，实际：%v", err)
	}
	// 放宽到 12：9 又变成合法（同一个数，结论随配置变）。
	gmRefineRules.MaxLevel = 12
	if err := validateEquipmentInstanceItem(0, EquipmentInstanceItem{Template: 1001, Mode: "reinforce", Level: 12, RefineLevel: intPtr(9)}); err != nil {
		t.Fatalf("配置上限 12 时 refine_level=9 应通过，实际：%v", err)
	}
	// 配置写歪（max_level 超过服务端 byte 字段能存的 255）：按 255 收口报错，
	// 绝不 byte(300) 静默截断成 44（服务端 BagEquipment.Refine 是 byte，equipment.go:128）。
	gmRefineRules.MaxLevel = 300
	if err := validateEquipmentInstanceItem(0, EquipmentInstanceItem{Template: 1001, Mode: "reinforce", Level: 12, RefineLevel: intPtr(300)}); err == nil || !strings.Contains(err.Error(), "0 到 255") {
		t.Fatalf("max_level=300 时应按 byte 上限 255 拒绝 300，实际：%v", err)
	}
	if err := validateEquipmentInstanceItem(0, EquipmentInstanceItem{Template: 1001, Mode: "reinforce", Level: 12, RefineLevel: intPtr(255)}); err != nil {
		t.Fatalf("max_level=300 时 refine_level=255 应通过，实际：%v", err)
	}
}

// TestValidateEquipmentInstanceItemRefineLevelWithoutRules 锁定正交字段也受"规则缺失即拒绝"约束：
// 强化 + refine_level 的行在 configs/refine.json 未装载时必须整体拒绝，不许悄悄按 0 处理。
func TestValidateEquipmentInstanceItemRefineLevelWithoutRules(t *testing.T) {
	previous := gmRefineRules
	gmRefineRules = nil
	t.Cleanup(func() { gmRefineRules = previous })

	for _, it := range []EquipmentInstanceItem{
		{Template: 1001, Mode: "reinforce", Level: 12, RefineLevel: intPtr(8)},
		{Template: 1001, Mode: "amplify", Level: 10, AmplifyType: 3, RefineLevel: intPtr(8)},
		{Template: 1001, RefineLevel: intPtr(8)},
	} {
		err := validateEquipmentInstanceItem(0, it)
		if err == nil || !strings.Contains(err.Error(), "refine.json 未装载") {
			t.Fatalf("规则未装载时必须拒绝锻造（%+v），实际：%v", it, err)
		}
	}
}

// TestLoadRefineRulesValidation 锁定规则的装载口径与服务端一致（版本必须是 1）。
func TestLoadRefineRulesValidation(t *testing.T) {
	previous := gmRefineRules
	t.Cleanup(func() { gmRefineRules = previous })

	dir := t.TempDir()
	if err := LoadRefineRules(filepath.Join(dir, "missing.json")); err == nil {
		t.Error("文件不存在时应报错")
	}
	bad := filepath.Join(dir, "bad.json")
	if err := os.WriteFile(bad, []byte(`{"version":2,"max_level":8,"record_offset":76}`), 0o600); err != nil {
		t.Fatal(err)
	}
	if err := LoadRefineRules(bad); err == nil {
		t.Error("版本不为 1 时应报错")
	}
	// 服务端同款兜底：max_level 缺失时按官方 +8（refine.go:87-92）。
	noMax := filepath.Join(dir, "nomax.json")
	if err := os.WriteFile(noMax, []byte(`{"version":1,"record_offset":76}`), 0o600); err != nil {
		t.Fatal(err)
	}
	if err := LoadRefineRules(noMax); err != nil {
		t.Fatal(err)
	}
	if got := RefineMaxLevel(); got != 8 {
		t.Fatalf("max_level 缺失时应退回 8，实际 %d", got)
	}
}

// TestValidateEquipmentInstanceItemRowLabel 锁定批量发放的报错能定位到行。
func TestValidateEquipmentInstanceItemRowLabel(t *testing.T) {
	loadRefineRulesForTest(t)
	err := validateEquipmentInstanceItem(3, EquipmentInstanceItem{Template: 1001, Mode: "amplify", Level: 1, AmplifyType: 9})
	if err == nil || !strings.HasPrefix(err.Error(), "第 3 行：") || !strings.Contains(err.Error(), "1001") {
		t.Fatalf("批量报错应带行号与装备模板，实际：%v", err)
	}
	// 单件请求（row=0）不带行号，保持原有文案形态。
	err = validateEquipmentInstanceItem(0, EquipmentInstanceItem{Template: 1001, Mode: "amplify", Level: 1, AmplifyType: 9})
	if err == nil || strings.Contains(err.Error(), "第 0 行") {
		t.Fatalf("单件请求不该出现行号，实际：%v", err)
	}
}

// TestNewInstanceReceiptReinforcePlusRefine 锁定正交回执：强化行也可以带锻造，
// 回执里 mode 仍是 reinforce（锻造不是一种"方式"），锻造信息走 refine_level/offset/state。
func TestNewInstanceReceiptReinforcePlusRefine(t *testing.T) {
	loadRefineRulesForTest(t)
	r := newInstanceReceipt("g1", 42, EquipmentInstanceItem{
		Template: 1001, Mode: instanceModeReinforce, Level: 12, RefineLevel: intPtr(8),
	})
	if r.Mode != instanceModeReinforce || r.Level != 12 {
		t.Fatalf("回执的方式/等级不对：%+v", r)
	}
	if r.RefineLevel == nil || *r.RefineLevel != 8 || r.RefineOffset == nil || *r.RefineOffset != 76 || !r.RefineStateWritten {
		t.Fatalf("回执应说明锻造 +8 写进了偏移 76 与服务端状态字段：%+v", r)
	}
	if r.AmplifyValueWritten || r.AmplifyValue != nil || r.AmplifyValueDerived {
		t.Fatalf("强化行不该有红字数值：%+v", r)
	}

	// 纯锻造（无方式）：mode 为空、等级为 0，锻造信息一样齐全。
	only := newInstanceReceipt("g1", 42, EquipmentInstanceItem{Template: 1001, RefineLevel: intPtr(5)})
	if only.Mode != "" || only.RefineLevel == nil || *only.RefineLevel != 5 || !only.RefineStateWritten {
		t.Fatalf("纯锻造回执不对：%+v", only)
	}

	// 只写强化：refine_* 三个字段都不出现（不能把"没锻造"显示成锻造 +0）。
	plain := newInstanceReceipt("g1", 42, EquipmentInstanceItem{Template: 1001, Mode: instanceModeReinforce, Level: 12})
	if plain.RefineLevel != nil || plain.RefineOffset != nil || plain.RefineStateWritten {
		t.Fatalf("没给锻造的行不该出现任何 refine 回执字段：%+v", plain)
	}
}

// TestReinforcePlusRefineReceiptSurvivesJSON 锁定界面的读取口径：一行强化+锻造的回执
// 里 mode 是 reinforce、refine_level=8（界面按它显示"且 锻造 +8"），而不是第三种 mode。
func TestReinforcePlusRefineReceiptSurvivesJSON(t *testing.T) {
	loadRefineRulesForTest(t)
	raw, err := json.Marshal(newInstanceReceipt("g1", 42, EquipmentInstanceItem{
		Template: 1001, Mode: instanceModeReinforce, Level: 12, RefineLevel: intPtr(8),
	}))
	if err != nil {
		t.Fatal(err)
	}
	var back map[string]any
	if err = json.Unmarshal(raw, &back); err != nil {
		t.Fatal(err)
	}
	if back["mode"] != "reinforce" || back["level"] != float64(12) ||
		back["refine_level"] != float64(8) || back["refine_offset"] != float64(76) || back["refine_state_written"] != true {
		t.Fatalf("强化+锻造回执 JSON = %s", raw)
	}
	if _, ok := back["amplify_value_written"]; ok {
		t.Fatalf("强化+锻造回执不该出现红字数值字段：%s", raw)
	}
}

// TestDefaultInstanceReasonRefineLevel 锁定审计原因把正交的锻造也写出来：
// 只写「强化 +12」会把同一件武器上的锻造等级在审计里悄悄盖掉。
func TestDefaultInstanceReasonRefineLevel(t *testing.T) {
	got := defaultInstanceReason([]EquipmentInstanceItem{
		{Template: 1, Mode: instanceModeReinforce, Level: 12, RefineLevel: intPtr(8)},
		{Template: 2, Mode: instanceModeReinforce, Level: 12, RefineLevel: intPtr(8)},
		{Template: 3, Mode: instanceModeAmplify, Level: 10, AmplifyType: 3, RefineLevel: intPtr(5)},
		{Template: 4, RefineLevel: intPtr(3)},
	})
	want := "GM 装备实例：强化 +12 且 锻造 +8 ×2；增幅 +10 力量 且 锻造 +5 ×1；锻造 +3 ×1"
	if got != want {
		t.Fatalf("defaultInstanceReason = %q, want %q", got, want)
	}
}

// TestNewInstanceReceiptMarksValue 锁定回执能区分"派生出来的红字数值"和"调用方显式给的"。
func TestNewInstanceReceiptMarksValue(t *testing.T) {
	loadRefineRulesForTest(t)
	derived := newInstanceReceipt("g1", 42, EquipmentInstanceItem{Template: 1001, Mode: "amplify", Level: 10, AmplifyType: 2})
	if !derived.AmplifyValueWritten || !derived.AmplifyValueDerived || derived.AmplifyValue == nil || *derived.AmplifyValue != 10 {
		t.Fatalf("按等级派生的红字数值应写进回执并标记为派生：%+v", derived)
	}
	if derived.AmplifyType != 2 || derived.Level != 10 || derived.Slot != 42 || derived.Grant != "g1" {
		t.Fatalf("回执字段不对：%+v", derived)
	}

	explicit := newInstanceReceipt("g1", 42, EquipmentInstanceItem{Template: 1001, Mode: "amplify", Level: 10, AmplifyType: 2, AmplifyValue: intPtr(0)})
	if !explicit.AmplifyValueWritten || explicit.AmplifyValueDerived || explicit.AmplifyValue == nil || *explicit.AmplifyValue != 0 {
		t.Fatalf("显式 0 必须被记为「已写且为 0，不是派生」：%+v", explicit)
	}

	reinforce := newInstanceReceipt("g1", 42, EquipmentInstanceItem{Template: 1001, Mode: "reinforce", Level: 10})
	if reinforce.AmplifyValueWritten || reinforce.AmplifyValue != nil {
		t.Fatalf("强化回执不该有增幅数值：%+v", reinforce)
	}
}

// TestDefaultInstanceReason 锁定批量发放的默认审计原因。
func TestDefaultInstanceReason(t *testing.T) {
	got := defaultInstanceReason([]EquipmentInstanceItem{
		{Template: 1, Mode: "reinforce", Level: 12},
		{Template: 2, Mode: "reinforce", Level: 12},
		{Template: 3, Mode: "amplify", Level: 10, AmplifyType: 3},
		{Template: 4, Mode: instanceModeRefine, Level: 8},
	})
	want := "GM 装备实例：强化 +12 ×2；增幅 +10 力量 ×1；锻造 +8 ×1"
	if got != want {
		t.Fatalf("defaultInstanceReason = %q, want %q", got, want)
	}

	// 组数超过 4 组时收尾成"等 N 种"，不把审计原因写成一篇清单。
	many := make([]EquipmentInstanceItem, 0, 6)
	for i := 0; i < 6; i++ {
		many = append(many, EquipmentInstanceItem{Template: uint32(i + 1), Mode: "reinforce", Level: byte(i + 1)})
	}
	if got := defaultInstanceReason(many); !strings.Contains(got, "等 6 种") {
		t.Fatalf("组数过多时应收尾为“等 N 种”，实际：%q", got)
	}
}

// TestRefineReceiptSurvivesJSON 锁定回执的 JSON 形态：界面就是按这些字段显示的。
func TestRefineReceiptSurvivesJSON(t *testing.T) {
	loadRefineRulesForTest(t)
	raw, err := json.Marshal(newInstanceReceipt("g1", 42, EquipmentInstanceItem{Template: 1001, Mode: instanceModeRefine, Level: 8}))
	if err != nil {
		t.Fatal(err)
	}
	var back map[string]any
	if err = json.Unmarshal(raw, &back); err != nil {
		t.Fatal(err)
	}
	if back["mode"] != "refine" || back["refine_offset"] != float64(76) || back["refine_state_written"] != true {
		t.Fatalf("锻造回执 JSON = %s", raw)
	}
	if _, ok := back["amplify_value_written"]; ok {
		t.Fatalf("锻造回执不该出现增幅字段：%s", raw)
	}
}
