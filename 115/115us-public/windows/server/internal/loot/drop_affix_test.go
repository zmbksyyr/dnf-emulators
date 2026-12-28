package loot

import (
	"bytes"
	"dfolan/internal/affix"
	"dfolan/internal/catalog"
	"dfolan/internal/catalog/pvf"
	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
	"encoding/json"
	"fmt"
	"strings"
	"testing"
)

// 掉落词缀接线（任务 I）的用例。
//
// 覆盖四件事：
//  1. 同一掉落身份两次生成逐字节相同（可复现）；
//  2. 非 4 槽模板走原路径，+127..142 全零、Record 不写；
//  3. 词缀池未初始化时掉落照常成功，只是没有词缀；
//  4. 转邮件附件与地面拾取记录逐字节相同；
//  5. GM/任务/商店共用的 AddEquipment/MailEquipment 不生成词缀。

const (
	dropCarrierTemplate uint32 = 990100001
	dropPlainTemplate   uint32 = 990100002
)

func dropAffixCells() []pvf.Token {
	var rows []pvf.Token
	for slot := 1; slot <= 4; slot++ {
		rows = append(rows,
			pvf.Token{Type: 0, Value: int32(slot)},
			pvf.Token{Type: 0, Value: -1},
			pvf.Token{Type: 0, Value: int32(40000 + slot)},
		)
	}
	return rows
}

func dropAffixEquipment(t *testing.T) *inventory.EquipmentCatalog {
	t.Helper()
	source := pvf.ArchiveSnapshot{Checksum: strings.Repeat("d", 64)}
	def := func(id uint32, fourSlot bool) inventory.EquipmentDefinition {
		fields := map[string][]pvf.Token{
			"[equipment type]": {{Type: 6, Text: "coat"}},
			"[rarity]":         {{Type: 0, Value: 2}},
			"[durability]":     {{Type: 0, Value: 60}},
			"[attach type]":    {{Type: 6, Text: "[free]"}},
		}
		if fourSlot {
			fields["[create random option]"] = dropAffixCells()
		}
		return inventory.EquipmentDefinition{
			ID: id, Path: fmt.Sprintf("equipment/character/coat/%d.equ", id),
			SHA256: strings.Repeat("b", 64), Fields: fields,
		}
	}
	eq, err := inventory.NewEquipmentCatalog(inventory.EquipmentCatalog{
		Source: source,
		Rows:   []inventory.EquipmentDefinition{def(dropCarrierTemplate, true), def(dropPlainTemplate, false)},
	}, source.Checksum)
	if err != nil {
		t.Fatal(err)
	}
	return eq
}

func dropAffixService(t *testing.T, eq *inventory.EquipmentCatalog) *Service {
	t.Helper()
	return &Service{
		Equipment: eq,
		Catalog:   catalog.LootCatalog{Source: eq.Source},
		BagRules:  inventory.BagRules{Model: "reference90-bag-v1", EquipmentSlots: [2]uint16{25, 40}},
	}
}

func dropAffixRole(t *testing.T, eq *inventory.EquipmentCatalog) Role {
	t.Helper()
	state, err := inventory.SaveBag(json.RawMessage("{}"), inventory.Bag{Version: "ordinary-bag-v1"})
	if err != nil {
		t.Fatal(err)
	}
	return Role{ConfigVersion: eq.Source.SaveIdentity(), State: state}
}

func dropAffixPlan(svc *Service, template uint32) PickupPlan {
	return PickupPlan{
		Drop: Drop{
			Run: "affix-run", Map: 7, Object: 4242, Slot: 9,
			Award: Award{Template: template, Amount: 1},
		},
		Catalog:  svc.Catalog,
		BagRules: svc.BagRules,
	}
}

func initDropAffixPool(t *testing.T) {
	t.Helper()
	if err := affix.Init(dropAffixPool(t)); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(affix.Reset)
}

func dropAffixPool(t *testing.T) *catalog.AffixPool {
	t.Helper()
	pool, err := catalog.LoadAffixPool("../../configs/affix_pool_by_position.json")
	if err != nil {
		t.Fatal(err)
	}
	return pool
}

func pickupRow(t *testing.T, state json.RawMessage, template uint32) inventory.BagEquipment {
	t.Helper()
	bag, err := inventory.ReadBag(state)
	if err != nil {
		t.Fatal(err)
	}
	for _, row := range bag.Equipment {
		if row.Template == template {
			return row
		}
	}
	t.Fatalf("背包里没有模板 %d", template)
	return inventory.BagEquipment{}
}

func TestDropAffixSameSeedProducesSameRecord(t *testing.T) {
	affix.Reset()
	initDropAffixPool(t)

	svc := dropAffixService(t, dropAffixEquipment(t))
	drop := dropAffixPlan(svc, dropCarrierTemplate).Drop

	first, ok := svc.dropEquipmentRecord(drop)
	if !ok {
		t.Fatal("4 槽载体没有生成记录")
	}
	second, ok := svc.dropEquipmentRecord(drop)
	if !ok {
		t.Fatal("第二次生成失败")
	}
	if len(first) != protocol.CurrentItemRecordSize {
		t.Fatalf("记录长度 = %d，want %d", len(first), protocol.CurrentItemRecordSize)
	}
	if !bytes.Equal(first, second) {
		t.Fatalf("同一掉落身份两次记录不一致：\n%x\n%x", first, second)
	}

	base := protocol.OrdinaryItem(0, dropCarrierTemplate, 0)
	if !bytes.Equal(first[:127], base[:127]) || !bytes.Equal(first[143:], base[143:]) {
		t.Fatal("Apply 写到了 +127..142 以外的字节")
	}
	if bytes.Equal(first[127:135], make([]byte, 8)) {
		t.Fatal("4 槽 id 区没有写入词缀")
	}
	if !bytes.Equal(first[135:143], make([]byte, 8)) {
		t.Fatalf("Value 必须保持 0，实际 %x", first[135:143])
	}
	t.Logf("模板 %d 词缀 id=%x", dropCarrierTemplate, first[127:135])
}

func TestDropAffixNonCarrierUsesLegacyPath(t *testing.T) {
	affix.Reset()
	initDropAffixPool(t)

	eq := dropAffixEquipment(t)
	svc := dropAffixService(t, eq)
	role := dropAffixRole(t, eq)

	updated, _, err := svc.PreparePickup(role, dropAffixPlan(svc, dropPlainTemplate))
	if err != nil {
		t.Fatal(err)
	}
	row := pickupRow(t, updated, dropPlainTemplate)
	if len(row.Record) != 0 {
		t.Fatalf("非 4 槽装备不应写 Record，实际 %d 字节", len(row.Record))
	}
	wire := inventory.EquipmentRow(row)
	if !bytes.Equal(wire[127:143], make([]byte, 16)) {
		t.Fatalf("非 4 槽装备 +127..142 应全零，实际 %x", wire[127:143])
	}
	t.Logf("非 4 槽模板 %d 的 +127..142 = %x（Record 未写）", dropPlainTemplate, wire[127:143])
}

func TestDropAffixWithoutPoolStillDrops(t *testing.T) {
	affix.Reset()
	t.Cleanup(affix.Reset)

	eq := dropAffixEquipment(t)
	svc := dropAffixService(t, eq)
	role := dropAffixRole(t, eq)

	updated, receipt, err := svc.PreparePickup(role, dropAffixPlan(svc, dropCarrierTemplate))
	if err != nil {
		t.Fatalf("池未初始化不应让掉落失败：%v", err)
	}
	if len(receipt) == 0 {
		t.Fatal("没有生成回执")
	}
	row := pickupRow(t, updated, dropCarrierTemplate)
	if len(row.Record) != 0 {
		t.Fatalf("池未初始化时不应生成词缀，Record = %d 字节", len(row.Record))
	}
	t.Log("池未初始化：掉落成功，Record 为空（降级）")
}

func TestDropAffixMailRecordMatchesGround(t *testing.T) {
	affix.Reset()
	initDropAffixPool(t)

	eq := dropAffixEquipment(t)
	svc := dropAffixService(t, eq)
	role := dropAffixRole(t, eq)
	plan := dropAffixPlan(svc, dropCarrierTemplate)

	updated, _, err := svc.PreparePickup(role, plan)
	if err != nil {
		t.Fatal(err)
	}
	ground := pickupRow(t, updated, dropCarrierTemplate).Record
	if len(ground) != protocol.CurrentItemRecordSize {
		t.Fatalf("地面记录长度 = %d", len(ground))
	}

	mail, err := svc.PreparePickupToMail(role, plan)
	if err != nil {
		t.Fatal(err)
	}
	if mail.Equipment == nil {
		t.Fatal("邮件附件不是装备")
	}
	if !bytes.Equal(ground, mail.Equipment.Record) {
		t.Fatalf("邮件附件与地面记录不一致：\n地面 %x\n邮件 %x", ground, mail.Equipment.Record)
	}
	t.Logf("邮件与地面记录逐字节一致（%d 字节）", len(ground))
}

// AddEquipment / MailEquipment 是 GM 发放、任务奖励、商店购买共用的发放路径；
// 词缀只在 PreparePickup / PreparePickupToMail 里写，这里必须保持原样。
func TestDropAffixNotGeneratedByGrantPaths(t *testing.T) {
	affix.Reset()
	initDropAffixPool(t)

	eq := dropAffixEquipment(t)
	bag := inventory.Bag{Version: "ordinary-bag-v1"}

	granted, slots, err := bag.AddEquipment(eq, [2]uint16{25, 40}, dropCarrierTemplate, 1)
	if err != nil {
		t.Fatal(err)
	}
	if len(slots) != 1 || len(granted.Equipment) != 1 {
		t.Fatalf("AddEquipment 结果异常：slots=%v rows=%d", slots, len(granted.Equipment))
	}
	if len(granted.Equipment[0].Record) != 0 {
		t.Fatalf("AddEquipment 不应生成词缀，Record = %d 字节", len(granted.Equipment[0].Record))
	}

	item, err := bag.MailEquipment(eq, dropCarrierTemplate)
	if err != nil {
		t.Fatal(err)
	}
	if item.Equipment == nil || len(item.Equipment.Record) != 0 {
		t.Fatal("MailEquipment 不应生成词缀")
	}
	t.Log("AddEquipment / MailEquipment 均未写 Record（GM/任务/商店路径不受影响）")
}
