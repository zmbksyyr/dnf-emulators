package inventory

import (
	"dfolan/internal/catalog/pvf"
	"encoding/binary"
	"testing"
)

// CMD81 一期重铸入口的硬保护用例（inventory 层）。
//
// 盯住两件事：
//  1. 只有模板层恰好声明 4 个 [create random option] 槽位的装备才会被判为可重铸；
//  2. 未命中时 QualityBoxRerollTarget 返回 FourSlot=false 且不报错、不改存档。
//
// 命中后的重抽与扣费编排由 workflow 层覆盖（quality_box_reroll_test.go）。

// fourRandomOptionValues 与 equipmentDefinitionFromScript 的实际输出一致：
// 标签 token 不进 Fields，只留下每组 3 个值（槽位 1..4、-1、option id）。
func fourRandomOptionValues() []pvf.Token {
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

func TestDeclaresFourRandomOptionSlots(t *testing.T) {
	if !declaresFourRandomOptionSlots(EquipmentDefinition{Fields: map[string][]pvf.Token{
		"[create random option]": fourRandomOptionValues(),
	}}) {
		t.Fatal("4 组完整声明应被认定为真 4 槽")
	}

	duplicate := fourRandomOptionValues()
	duplicate[3] = pvf.Token{Type: 0, Value: 1} // 第二组首值改成 1，与第一组重复
	outOfRange := fourRandomOptionValues()
	outOfRange[3] = pvf.Token{Type: 0, Value: 5}
	textSlot := fourRandomOptionValues()
	textSlot[3] = pvf.Token{Type: 6, Text: "1"}

	cases := map[string][]pvf.Token{
		"空模板":   nil,
		"只有一组":  fourRandomOptionValues()[:3],
		"三组":    fourRandomOptionValues()[:9],
		"五组":    append(fourRandomOptionValues(), fourRandomOptionValues()[0:3]...),
		"槽位重复":  duplicate,
		"槽位越界":  outOfRange,
		"槽位是文本": textSlot,
	}
	for name, rows := range cases {
		d := EquipmentDefinition{Fields: map[string][]pvf.Token{"[create random option]": rows}}
		if declaresFourRandomOptionSlots(d) {
			t.Fatalf("%s：不应被认定为真 4 槽", name)
		}
	}
}

func TestQualityBoxRerollTargetRejectsPlainEquipment(t *testing.T) {
	s, role := qualityBoxFixture(t, qualityBoxFixtureOpts{cells: qualityBoxToolCells(-1), amount: 2})
	before := qualityBoxRecord(t, role.State, qualityBoxGearSlot)
	target, err := s.QualityBoxRerollTarget(role, qualityBoxRequest(0))
	if err != nil {
		t.Fatalf("普通装备不应报错，实际 %v", err)
	}
	if target.FourSlot {
		t.Fatal("没有 [create random option] 的普通装备必须回退原生逻辑")
	}
	// 预检不写盘：原存档的 +127..142 与种子都保持原样。
	after := qualityBoxRecord(t, role.State, qualityBoxGearSlot)
	if !bytesEqual(before, after) {
		t.Fatal("预检不应改动原存档")
	}
	if binary.LittleEndian.Uint32(after[6:10]) != 0 || !allZero(after[127:143]) {
		t.Fatal("普通装备的品级种子/词缀区必须保持原值")
	}
}

func TestQualityBoxRerollTargetFindsFourSlotTemplate(t *testing.T) {
	s, role := qualityBoxFixture(t, qualityBoxFixtureOpts{cells: qualityBoxToolCells(-1), amount: 2})
	def := s.Catalog.index[qualityBoxGearTmpl]
	def.Fields["[create random option]"] = fourRandomOptionValues()
	s.Catalog.index[qualityBoxGearTmpl] = def

	target, err := s.QualityBoxRerollTarget(role, qualityBoxRequest(0))
	if err != nil {
		t.Fatal(err)
	}
	if !target.FourSlot {
		t.Fatal("真 4 槽模板应命中重铸分支")
	}
	if target.EquipmentType != "coat" {
		t.Fatalf("装备类型应透传 coat，实际 %q", target.EquipmentType)
	}
	if target.GradeSeed != 0 || binary.LittleEndian.Uint32(target.Before[6:10]) != 0 {
		t.Fatal("预检不应改动品级种子")
	}
}

func allZero(b []byte) bool {
	for _, v := range b {
		if v != 0 {
			return false
		}
	}
	return true
}
