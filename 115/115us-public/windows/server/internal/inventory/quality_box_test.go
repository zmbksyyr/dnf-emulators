package inventory

import (
	"bytes"
	"dfolan/internal/catalog"
	"dfolan/internal/catalog/pvf"
	"dfolan/internal/game/protocol"
	"encoding/binary"
	"encoding/json"
	"fmt"
	"log"
	"strings"
	"testing"
)

// CMD81（物品工具调整装备品级）的业务落地用例。
//
// 盯住四件事：
//  1. 种子必须写进装备行 [6:10]（客户端 sub_145A797E0 就读这一格摇品级）；
//  2. 材料必须真的扣掉，最后一份时整行移除；
//  3. 宠物槽 26 / 已封印 / 品质黑名单 / 非工具材料必须拒绝，且事务不产生新状态；
//  4. 种子落在已取证的 LCG 区间（protocol.ResetItemAttrSeedFloor..SeedCeiling），避开客户端预留区与定值表。
const (
	qualityBoxGearSlot = 25
	qualityBoxMatSlot  = 77
	qualityBoxGearTmpl = 900000002 // 本用例专用装备模板（注入装备目录）
	qualityBoxToolTmpl = 910000001 // 本用例专用工具模板（注入可堆叠索引）
	qualityBoxGearRar  = 2         // 测试装备的品质
	qualityBoxGearLvl  = 100       // 测试装备的等级
)

// qualityBoxToolCells 造一份「物品工具」的脚本格；bannedRarity<0 表示没有品质黑名单。
func qualityBoxToolCells(bannedRarity int32) []pvf.Token {
	cells := []pvf.Token{
		{Type: 3, Text: "[action type]"}, {Type: 6, Text: "[fixed probability kaleido]"},
		{Type: 3, Text: "[mod attr available level]"}, {Type: 0, Value: 0}, {Type: 0, Value: 110},
	}
	if bannedRarity >= 0 {
		cells = append(cells, pvf.Token{Type: 3, Text: "[unused rarity]"},
			pvf.Token{Type: 0, Value: bannedRarity})
	}
	return cells
}

type qualityBoxFixtureOpts struct {
	cells  []pvf.Token
	amount uint32
	worn   bool
	sealed bool
}

// qualityBoxFixture 装一件普通装备 + 一份工具材料。
func qualityBoxFixture(t *testing.T, opts qualityBoxFixtureOpts) (*WearService, Role) {
	t.Helper()
	c, e := catalog.LoadCharacters("../../configs/characters.next25.json")
	if e != nil {
		t.Fatal(e)
	}
	eq, e := LoadEquipmentCatalog("../../configs/equipment.current35.json", c.Source.Checksum)
	if e != nil {
		t.Fatal(e)
	}
	eq.index[qualityBoxGearTmpl] = EquipmentDefinition{
		ID:     qualityBoxGearTmpl,
		Path:   "equipment/character/common/jacket/cloth/quality_box_test.equ",
		SHA256: strings.Repeat("b", 64),
		Fields: map[string][]pvf.Token{
			"[equipment type]": {{Type: 6, Text: "coat"}},
			"[minimum level]":  {{Type: 0, Value: qualityBoxGearLvl}},
			"[rarity]":         {{Type: 0, Value: qualityBoxGearRar}},
		},
	}
	rec := make([]byte, protocol.CurrentItemRecordSize)
	binary.LittleEndian.PutUint16(rec[0:], qualityBoxGearSlot)
	binary.LittleEndian.PutUint32(rec[2:], qualityBoxGearTmpl)
	if opts.sealed {
		rec[13] = 1
	}
	gear := BagEquipment{Slot: qualityBoxGearSlot, Template: qualityBoxGearTmpl, Record: rec}
	bag := Bag{
		Version: "ordinary-bag-v1",
		Items:   []BagItem{{Slot: qualityBoxMatSlot, Template: qualityBoxToolTmpl, Amount: opts.amount}},
	}
	if opts.worn {
		bag.Worn = []BagEquipment{gear}
	} else {
		bag.Equipment = []BagEquipment{gear}
	}
	loot := &catalog.LootCatalog{Items: map[uint32]catalog.LootItem{
		qualityBoxToolTmpl: {ID: qualityBoxToolTmpl, Kind: "stackable",
			Script: catalog.ScriptRecord{Path: "stackable/quality_box_test.stk", Cells: opts.cells}},
	}}
	state, e := SaveBag(json.RawMessage(`{"level":100,"advancement":0}`), bag)
	if e != nil {
		t.Fatal(e)
	}
	return &WearService{Catalog: eq, AvatarRecastLoot: loot}, Role{ConfigVersion: c.Source.SaveIdentity(), State: state}
}

func qualityBoxRequest(listType byte) protocol.ResetItemAttrRequest {
	return protocol.ResetItemAttrRequest{
		Slot: qualityBoxGearSlot, Template: qualityBoxGearTmpl,
		ListType: listType, MaterialSlot: qualityBoxMatSlot,
	}
}

func qualityBoxRecord(t *testing.T, state json.RawMessage, slot uint16) []byte {
	t.Helper()
	bag, e := ReadBag(state)
	if e != nil {
		t.Fatal(e)
	}
	rows := append(append([]BagEquipment(nil), bag.Equipment...), bag.Worn...)
	for _, gear := range rows {
		if gear.Slot == slot {
			return gear.Record
		}
	}
	t.Fatalf("存档里没有槽位 %d 的装备", slot)
	return nil
}

func TestApplyQualityBoxWritesSeedAndConsumesTool(t *testing.T) {
	for _, worn := range []bool{false, true} {
		listType := byte(0)
		if worn {
			listType = 3
		}
		s, role := qualityBoxFixture(t, qualityBoxFixtureOpts{cells: qualityBoxToolCells(-1), amount: 2, worn: worn})
		before := qualityBoxRecord(t, role.State, qualityBoxGearSlot)
		next, out, e := s.ApplyQualityBox(role, qualityBoxRequest(listType))
		if e != nil {
			t.Fatalf("worn=%v 调整品级失败：%v", worn, e)
		}
		if out.Space != listType {
			t.Fatalf("worn=%v 回包容器 %d，期望 %d", worn, out.Space, listType)
		}
		if out.Seed < protocol.ResetItemAttrSeedFloor || out.Seed > protocol.ResetItemAttrSeedCeiling {
			t.Fatalf("种子 %d 落在客户端定值表/预留区之外", out.Seed)
		}
		if out.Grade != protocol.QualityGradeForSeed(out.Seed) {
			t.Fatalf("回执品级 %d 与种子 %d 的客户端算法不一致", out.Grade, out.Seed)
		}
		rec := qualityBoxRecord(t, next, qualityBoxGearSlot)
		if got := binary.LittleEndian.Uint32(rec[6:10]); got != out.Seed {
			t.Fatalf("worn=%v 装备行 [6:10] = %d，期望种子 %d", worn, got, out.Seed)
		}
		// 槽位、模板、封印位不能被种子写入动到。
		if !bytesEqual(rec[0:6], before[0:6]) || rec[13] != before[13] {
			t.Fatalf("worn=%v 写种子时把装备行的定位字段改坏了", worn)
		}
		bag, e := ReadBag(next)
		if e != nil {
			t.Fatal(e)
		}
		if len(bag.Items) != 1 || bag.Items[0].Amount != 1 || bag.Items[0].Slot != qualityBoxMatSlot {
			t.Fatalf("worn=%v 材料应该从 2 份扣到 1 份，实际 %+v", worn, bag.Items)
		}
	}
}

func TestApplyQualityBoxRemovesEmptiedToolRow(t *testing.T) {
	s, role := qualityBoxFixture(t, qualityBoxFixtureOpts{cells: qualityBoxToolCells(-1), amount: 1})
	next, out, e := s.ApplyQualityBox(role, qualityBoxRequest(0))
	if e != nil {
		t.Fatal(e)
	}
	if out.MaterialRemaining != 0 {
		t.Fatalf("最后一份材料的剩余应该是 0，实际 %d", out.MaterialRemaining)
	}
	bag, e := ReadBag(next)
	if e != nil {
		t.Fatal(e)
	}
	for _, item := range bag.Items {
		if item.Slot == qualityBoxMatSlot {
			t.Fatalf("材料用光后整行必须移除，实际留下 %+v", item)
		}
	}
}

func TestApplyQualityBoxRefusals(t *testing.T) {
	cases := []struct {
		name   string
		opts   qualityBoxFixtureOpts
		mutate func(*protocol.ResetItemAttrRequest)
		reason string
	}{
		{name: "非工具材料", opts: qualityBoxFixtureOpts{amount: 1}, reason: "不是装备属性调整工具"},
		{name: "品质黑名单", opts: qualityBoxFixtureOpts{cells: qualityBoxToolCells(qualityBoxGearRar), amount: 1},
			reason: "不能作用于品质"},
		{name: "等级越界", opts: qualityBoxFixtureOpts{cells: []pvf.Token{
			{Type: 3, Text: "[mod attr available level]"}, {Type: 0, Value: 0}, {Type: 0, Value: 60}}, amount: 1},
			reason: "不在该工具允许的"},
		{name: "已封印", opts: qualityBoxFixtureOpts{cells: qualityBoxToolCells(-1), amount: 1, sealed: true},
			reason: "已封印"},
		{name: "穿戴栏里没有该装备", opts: qualityBoxFixtureOpts{cells: qualityBoxToolCells(-1), amount: 1},
			mutate: func(r *protocol.ResetItemAttrRequest) { r.Slot = 30 }, reason: "不在这个角色的背包"},
		{name: "金币槽当材料", opts: qualityBoxFixtureOpts{cells: qualityBoxToolCells(-1), amount: 1},
			mutate: func(r *protocol.ResetItemAttrRequest) { r.MaterialSlot = 0 }, reason: "材料槽位无效"},
		{name: "材料槽是空的", opts: qualityBoxFixtureOpts{cells: qualityBoxToolCells(-1), amount: 1},
			mutate: func(r *protocol.ResetItemAttrRequest) { r.MaterialSlot = 999 }, reason: "材料不在这个角色的背包里"},
	}
	for _, tc := range cases {
		s, role := qualityBoxFixture(t, tc.opts)
		r := qualityBoxRequest(0)
		if tc.mutate != nil {
			tc.mutate(&r)
		}
		next, _, e := s.ApplyQualityBox(role, r)
		if e == nil {
			t.Fatalf("%s：期望被拒，实际通过", tc.name)
		}
		if !strings.Contains(e.Error(), tc.reason) {
			t.Fatalf("%s：拒绝原因 %q 没有说明 %q", tc.name, e.Error(), tc.reason)
		}
		if next != nil {
			t.Fatalf("%s：被拒时不能产生新的存档状态", tc.name)
		}
		rec := qualityBoxRecord(t, role.State, qualityBoxGearSlot)
		if got := binary.LittleEndian.Uint32(rec[6:10]); got != 0 {
			t.Fatalf("%s：被拒后原存档的装备行仍被写了种子 %d", tc.name, got)
		}
	}
}

func TestApplyQualityBoxRejectsCreatureSlotRow(t *testing.T) {
	// 宠物槽 26 的 [6:10] 是宠物实例键（equipment.go:431），必须拒绝而不是覆盖。
	s, role := qualityBoxFixture(t, qualityBoxFixtureOpts{cells: qualityBoxToolCells(-1), amount: 1, worn: true})
	bag, e := ReadBag(role.State)
	if e != nil {
		t.Fatal(e)
	}
	rec := make([]byte, protocol.CurrentItemRecordSize)
	binary.LittleEndian.PutUint16(rec[0:], 26)
	binary.LittleEndian.PutUint32(rec[2:], qualityBoxGearTmpl)
	binary.LittleEndian.PutUint32(rec[6:10], 7) // 已存在的宠物实例键
	bag.Worn = []BagEquipment{{Slot: 26, Template: qualityBoxGearTmpl, Record: rec}}
	state, e := SaveBag(role.State, bag)
	if e != nil {
		t.Fatal(e)
	}
	role.State = state
	_, _, e = s.ApplyQualityBox(role, protocol.ResetItemAttrRequest{
		Slot: 26, Template: qualityBoxGearTmpl, ListType: 3, MaterialSlot: qualityBoxMatSlot})
	if e == nil || !strings.Contains(e.Error(), "宠物实例键") {
		t.Fatalf("宠物槽 26 必须因实例键冲突被拒，实际 %v", e)
	}
}

func TestApplyQualityBoxNeedsToolSource(t *testing.T) {
	s, role := qualityBoxFixture(t, qualityBoxFixtureOpts{cells: qualityBoxToolCells(-1), amount: 1})
	s.AvatarRecastLoot = nil
	if _, _, e := s.ApplyQualityBox(role, qualityBoxRequest(0)); e == nil ||
		!strings.Contains(e.Error(), "规则源未装载") {
		t.Fatalf("规则源未装载时应该整体拒绝，实际 %v", e)
	}
}

func bytesEqual(a, b []byte) bool {
	if len(a) != len(b) {
		return false
	}
	for i := range a {
		if a[i] != b[i] {
			return false
		}
	}
	return true
}

// 声明了 [create random option] 但不是合法 4 组时，必须按非载体处理并打 WARN，
// 不能静默当成普通装备 —— 否则 PVF 漏改在真服上很难发现。
func TestFourSlotCarrierWarnsWhenDeclarationIsNotFourGroups(t *testing.T) {
	const id uint32 = 990100003
	source := pvf.ArchiveSnapshot{Checksum: strings.Repeat("e", 64)}
	eq, err := NewEquipmentCatalog(EquipmentCatalog{
		Source: source,
		Rows: []EquipmentDefinition{{
			ID: id, Path: "equipment/character/coat/partial.equ", SHA256: strings.Repeat("b", 64),
			Fields: map[string][]pvf.Token{
				"[equipment type]": {{Type: 6, Text: "coat"}},
				"[rarity]":         {{Type: 0, Value: 2}},
				"[durability]":     {{Type: 0, Value: 60}},
				"[attach type]":    {{Type: 6, Text: "[free]"}},
				// 只声明 2 组（6 token），不是合法 4 组。
				"[create random option]": {
					{Type: 0, Value: 1}, {Type: 0, Value: -1}, {Type: 0, Value: 40001},
					{Type: 0, Value: 2}, {Type: 0, Value: -1}, {Type: 0, Value: 40002},
				},
			},
		}},
	}, source.Checksum)
	if err != nil {
		t.Fatal(err)
	}

	var buf bytes.Buffer
	oldOut, oldFlags := log.Writer(), log.Flags()
	log.SetOutput(&buf)
	log.SetFlags(0)
	defer func() {
		log.SetOutput(oldOut)
		log.SetFlags(oldFlags)
	}()

	if eq.FourSlotCarrier(id) {
		t.Fatal("2 组声明不是 4 槽载体")
	}
	warn := buf.String()
	if !strings.Contains(warn, "WARN") || !strings.Contains(warn, fmt.Sprintf("模板 %d", id)) || !strings.Contains(warn, "6 token") {
		t.Fatalf("warn = %q", warn)
	}
	before := buf.Len()
	eq.FourSlotCarrier(id)
	if buf.Len() != before {
		t.Fatal("同一模板不应重复刷 WARN")
	}
	t.Log(strings.TrimSpace(warn))
}
