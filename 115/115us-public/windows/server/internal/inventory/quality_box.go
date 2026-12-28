package inventory

import (
	"crypto/rand"
	"dfolan/internal/game/protocol"
	"encoding/binary"
	"encoding/json"
	"fmt"
	"log"
	"math/big"
	"strings"
	"sync"
)

// CMD81（ENUM_CMDPACKET_RESET_ITEM_ATTR）＝「物品工具」重算装备的 Data 种子。
//
// 客户端把种子落在装备实例行的 [6:10]（`Data` 段），再由 sub_145A797E0 按种子摇出品级 0..4
// 并渲染颜色/排序；服务端只负责「扣材料 + 选种子 + 回包」。
//
// 材料资格**不靠硬编码模板表**，直接读材料自己的 `.stk`：
//   - `[mod attr available level] <min> <max>` —— 声明这是「装备属性调整工具」及可用等级区间
//     （10150860 / 10150903 等工具脚本里都有这一格，取证转储见 temp/qualitybox-probe/pvf/）；
//   - `[action type]` 含 kaleido —— 万花筒系工具走同一条命令；
//   - `[unused rarity]` —— 该工具禁止作用的目标品质（强化券已有同一判据，见 reinforcement.go:187）。
//
// 目标侧限制：宠物槽 26 的 [6:10] 是宠物实例键（equipment.go:431 注释），时装/宠物/秘宝空间
// （EquipmentBagSpace 非 0）的行同段另有他用，一律拒绝；已封印（record[13]）拒绝，
// 对应客户端 dstr 1694「This item is already sealed.」。
//
// ★ 一期重铸入口（2026-11-09）：目标是**真 4 槽装备**（模板恰好声明 4 个
// `[create random option]` 槽位）时，可选走「整池单槽重铸」。该分支只改 +127..142，
// 绝不改 [6:10] 的品级种子；判定不命中一律回退本文件的原生逻辑，一个字节都不动。

// QualityBoxReceipt 是一次 CMD81 的成功结果。
type QualityBoxReceipt struct {
	Space             byte         `json:"space"`
	Slot              uint16       `json:"slot"`
	Template          uint32       `json:"template"`
	Seed              uint32       `json:"seed"`
	Grade             byte         `json:"grade"`
	MaterialSlot      uint16       `json:"material_slot"`
	MaterialTemplate  uint32       `json:"material_template"`
	MaterialRemaining uint32       `json:"material_remaining"`
	MaterialPath      string       `json:"material_path"`
	TargetRarity      int32        `json:"target_rarity"`
	TargetLevel       int32        `json:"target_level"`
	AllowedLevelMin   int32        `json:"allowed_level_min"`
	AllowedLevelMax   int32        `json:"allowed_level_max"`
	Equipment         BagEquipment `json:"equipment"`
	// Reroll 标记本次走的是 4 槽重铸分支（品级种子不变，只重抽一个词缀槽）。
	Reroll         bool   `json:"reroll"`
	RerollSlot     int    `json:"reroll_slot,omitempty"`
	RerollPosition string `json:"reroll_position,omitempty"`
}

// qualityBoxPlan 是通过全部原生校验后的待写入状态；原生与重铸分支共用同一套校验，
// 避免两条路径对「什么算合法工具/目标」产生分歧。
type qualityBoxPlan struct {
	state         json.RawMessage
	bag           Bag
	space         byte
	items         []BagEquipment
	index         int
	gear          BagEquipment
	material      BagItem
	materialIndex int
	rule          qualityBoxToolRule
	rarity        int32
	level         int32
	definition    EquipmentDefinition
	row           [protocol.CurrentItemRecordSize]byte
}

// qualityBoxRerollMark 只用于回执标注，零值表示原生品级逻辑。
type qualityBoxRerollMark struct {
	Applied  bool
	Slot     int
	Position string
}

// ApplyQualityBox 校验目标装备与材料工具，写回新种子并扣掉一份材料。
func (s *WearService) ApplyQualityBox(role Role, r protocol.ResetItemAttrRequest) (json.RawMessage, QualityBoxReceipt, error) {
	plan, err := s.planQualityBox(role, r)
	if err != nil {
		return nil, QualityBoxReceipt{}, err
	}
	seed, err := qualityBoxSeed()
	if err != nil {
		return nil, QualityBoxReceipt{}, err
	}
	row := plan.row
	// 种子写进 Data 段：客户端读同一格摇品级（protocol.QualityGradeForSeed 复现其算法）。
	binary.LittleEndian.PutUint32(row[6:10], seed)
	return s.finishQualityBox(plan, row, seed, qualityBoxRerollMark{})
}

// planQualityBox 执行原生 CMD81 的全部目标/材料校验。错误信息与拒绝类别保持原样。
func (s *WearService) planQualityBox(role Role, r protocol.ResetItemAttrRequest) (qualityBoxPlan, error) {
	var plan qualityBoxPlan
	bag, err := ReadBag(role.State)
	if err != nil {
		return plan, err
	}
	space, items, index := bag.findEquipment(r.ListType, r.Slot, r.Template)
	if index < 0 {
		return plan, Refuse(RefusalItems, "目标装备不在这个角色的背包或穿戴栏里")
	}
	gear := items[index]
	if err = gear.ValidateRecord(); err != nil {
		return plan, err
	}
	if gear.Slot == 26 {
		return plan, Refuse(RefusalEquipment, "宠物栏装备行的第 6..10 字节是宠物实例键，不能用调整工具覆盖")
	}
	if !EquipmentBodySlot(gear.Slot) {
		return plan, Refuse(RefusalEquipment, "槽位 %d 不是装备本体槽，不能用调整工具", gear.Slot)
	}
	d, err := s.Catalog.Definition(gear.Template)
	if err != nil {
		return plan, err
	}
	kind := d.Fields["[equipment type]"]
	if len(kind) == 0 || kind[0].Type != 6 {
		return plan, Refuse(RefusalEquipment, "目标不是装备")
	}
	if EquipmentBagSpace(kind[0].Text) != 0 {
		return plan, Refuse(RefusalEquipment, "时装/宠物/秘宝空间的物品不走装备品级调整")
	}
	row := EquipmentRow(gear)
	if row[13] != 0 {
		return plan, Refuse(RefusalLimit, "已封印的装备不能使用物品工具")
	}
	material, materialIndex, err := bag.qualityBoxMaterial(r.MaterialSlot)
	if err != nil {
		return plan, Refuse(RefusalItems, "%s", err.Error())
	}
	rule, err := s.qualityBoxToolRule(material.Template)
	if err != nil {
		return plan, Refuse(RefusalItems, "%s", err.Error())
	}
	level, ok := singleInt(d, "[minimum level]")
	if !ok {
		return plan, Refuse(RefusalUnsupported, "无法核对目标装备等级")
	}
	if rule.hasLevels && (level < rule.minLevel || level > rule.maxLevel) {
		return plan, Refuse(RefusalUnsupported, "目标装备等级 %d 不在该工具允许的 %d..%d 区间", level, rule.minLevel, rule.maxLevel)
	}
	rarity, hasRarity := singleInt(d, "[rarity]")
	if len(rule.unusedRarity) > 0 {
		if !hasRarity {
			return plan, Refuse(RefusalUnsupported, "无法核对目标装备品质")
		}
		for _, banned := range rule.unusedRarity {
			if banned == rarity {
				return plan, Refuse(RefusalUnsupported, "该工具不能作用于品质 %d 的装备", rarity)
			}
		}
	}
	return qualityBoxPlan{
		state: role.State, bag: bag, space: space, items: items, index: index, gear: gear,
		material: material, materialIndex: materialIndex, rule: rule,
		rarity: rarity, level: level, definition: d, row: row,
	}, nil
}

// finishQualityBox 把最终 181 字节行与回执落库，并扣掉一份材料。
func (s *WearService) finishQualityBox(plan qualityBoxPlan, row [protocol.CurrentItemRecordSize]byte, seed uint32, mark qualityBoxRerollMark) (json.RawMessage, QualityBoxReceipt, error) {
	remaining := plan.material.Amount - 1
	rows := append([]BagItem(nil), plan.bag.Items...)
	if remaining == 0 {
		rows = append(rows[:plan.materialIndex:plan.materialIndex], rows[plan.materialIndex+1:]...)
	} else {
		rows[plan.materialIndex].Amount = remaining
	}
	gear := plan.gear
	gear.Record = append([]byte(nil), row[:]...)
	items := append([]BagEquipment(nil), plan.items...)
	items[plan.index] = gear
	bag := plan.bag
	if plan.space == 3 {
		bag.Worn = items
	} else {
		bag.Equipment = items
	}
	bag.Items = rows

	out := QualityBoxReceipt{
		Space: plan.space, Slot: gear.Slot, Template: gear.Template,
		Seed: seed, Grade: protocol.QualityGradeForSeed(seed),
		MaterialSlot: plan.material.Slot, MaterialTemplate: plan.material.Template,
		MaterialRemaining: remaining, MaterialPath: plan.rule.path,
		TargetRarity: plan.rarity, TargetLevel: plan.level,
		AllowedLevelMin: plan.rule.minLevel, AllowedLevelMax: plan.rule.maxLevel,
		Equipment: gear,
		Reroll:    mark.Applied, RerollSlot: mark.Slot, RerollPosition: mark.Position,
	}
	out.Equipment.Record = append([]byte(nil), gear.Record...)

	next, err := SaveBag(plan.state, bag)
	if err != nil {
		return nil, out, err
	}
	return next, out, nil
}

// QualityBoxRerollTarget 是重铸分支的只读预检结果。FourSlot=false 表示目标不是
// 真 4 槽装备，调用方必须原样走原生品级逻辑。
type QualityBoxRerollTarget struct {
	FourSlot       bool
	EquipmentType  string
	RerollSlot     int
	RerollPosition string
	Before         [protocol.CurrentItemRecordSize]byte
	GradeSeed      uint32
	// Rarity 是模板 `[rarity]`，供 value 重铸取档位表；未声明时为 0。
	Rarity uint8
	// ItemUID 是 value 保底计数使用的装备实例键。当前存档没有稳定的实例 id，
	// 用「空间:槽位:模板」代替：重启/重登后不变；把装备换到别的格子会被视为新实例。
	ItemUID string
	plan    qualityBoxPlan
}

// QualityBoxRerollTarget 校验目标并返回重铸所需的最小信息，不写盘、不扣费。
//
// 判定条件只认模板层的 `[create random option]`：恰好 4 组、首值覆盖 1..4。
// 不满足时 FourSlot=false 且不报错。
func (s *WearService) QualityBoxRerollTarget(role Role, r protocol.ResetItemAttrRequest) (QualityBoxRerollTarget, error) {
	plan, err := s.planQualityBox(role, r)
	if err != nil {
		return QualityBoxRerollTarget{}, err
	}
	if !declaresFourRandomOptionSlots(plan.definition) {
		return QualityBoxRerollTarget{}, nil
	}
	kind := plan.definition.Fields["[equipment type]"][0]
	rarity := uint8(0)
	if plan.rarity >= 0 && plan.rarity <= 0xFF {
		rarity = uint8(plan.rarity)
	}
	return QualityBoxRerollTarget{
		FourSlot:      true,
		EquipmentType: kind.Text,
		Before:        plan.row,
		GradeSeed:     binary.LittleEndian.Uint32(plan.row[6:10]),
		Rarity:        rarity,
		ItemUID:       fmt.Sprintf("%d:%d:%d", plan.space, plan.gear.Slot, plan.gear.Template),
		plan:          plan,
	}, nil
}

// CommitQualityBoxReroll 在角色事务内复核目标未变化，再写入预计算的重铸行并扣一份箱子。
// 复核失败返回错误；调用方负责把已经扣掉的晶体退回。
func (s *WearService) CommitQualityBoxReroll(role Role, r protocol.ResetItemAttrRequest, target QualityBoxRerollTarget, record [protocol.CurrentItemRecordSize]byte) (json.RawMessage, QualityBoxReceipt, error) {
	if !target.FourSlot {
		return nil, QualityBoxReceipt{}, fmt.Errorf("重铸目标不是真 4 槽装备")
	}
	plan, err := s.planQualityBox(role, r)
	if err != nil {
		return nil, QualityBoxReceipt{}, err
	}
	if plan.row != target.Before {
		return nil, QualityBoxReceipt{}, fmt.Errorf("目标装备在扣费与写入之间发生变化，已取消本次重铸")
	}
	// 硬保护：重铸分支绝不能顺带改到品级区间。
	if binary.LittleEndian.Uint32(record[6:10]) != target.GradeSeed {
		return nil, QualityBoxReceipt{}, fmt.Errorf("重铸记录意外改动了品级种子")
	}
	return s.finishQualityBox(plan, record, target.GradeSeed,
		qualityBoxRerollMark{Applied: true, Slot: target.RerollSlot, Position: target.RerollPosition})
}

// qualityBoxRerollSlots 是原生装备行能容纳的词缀槽数。
const qualityBoxRerollSlots = 4

// fourSlotWarned 记录已经 warn 过的模板，避免每次掉落都刷同一条日志。
var fourSlotWarned sync.Map

// FourSlotCarrier 报告模板是不是真 4 槽载体，供掉落链路判断是否生成词缀。
//
// 判据与 CMD81 重铸入口共用 declaresFourRandomOptionSlots（只认模板层的
// `[create random option]`，不看 id 段或等级段），保证两处对"什么算 4 槽装备"
// 的口径完全一致。
//
// 声明了该段但不是合法 4 组（2 组、3 组、token 数不对或槽位号重复）时按非载体
// 处理，并按模板打一条 WARN —— 不能静默当成普通装备，否则 PVF 漏改很难发现。
func (c *EquipmentCatalog) FourSlotCarrier(id uint32) bool {
	if c == nil {
		return false
	}
	d, err := c.Definition(id)
	if err != nil {
		return false
	}
	rows := d.Fields["[create random option]"]
	if len(rows) == 0 {
		return false
	}
	if declaresFourRandomOptionSlots(d) {
		return true
	}
	if _, seen := fourSlotWarned.LoadOrStore(id, struct{}{}); !seen {
		log.Printf("WARN: 装备模板 %d 声明了 [create random option]，但不是合法的 4 组共 %d token（实际 %d token），按非 4 槽载体处理",
			id, qualityBoxRerollSlots*3, len(rows))
	}
	return false
}

// declaresFourRandomOptionSlots 报告模板是否声明了 4 个 `[create random option]` 槽位。
//
// 源脚本里每个声明固定是 3 个 token（槽位号 1..4、-1、option id），4 组共 12 个；
// 只有「恰好 12 个 token、每 3 个一组首值为 1..4 且不重复」才认定为真 4 槽。
// 其它数量/顺序一律返回 false —— 宁可回退原生，也不猜 id 段或等级段。
func declaresFourRandomOptionSlots(d EquipmentDefinition) bool {
	rows := d.Fields["[create random option]"]
	if len(rows) != qualityBoxRerollSlots*3 {
		return false
	}
	var seen [qualityBoxRerollSlots + 1]bool
	for i := 0; i+2 < len(rows); i += 3 {
		slot := rows[i]
		if slot.Type != 0 || slot.Value < 1 || slot.Value > qualityBoxRerollSlots || seen[slot.Value] {
			return false
		}
		seen[slot.Value] = true
	}
	for n := 1; n <= qualityBoxRerollSlots; n++ {
		if !seen[n] {
			return false
		}
	}
	return true
}

// qualityBoxToolRule 是从材料 `.stk` 读出的工具资格。
type qualityBoxToolRule struct {
	path         string
	hasLevels    bool
	minLevel     int32
	maxLevel     int32
	unusedRarity []int32
}

// qualityBoxToolRule 读材料脚本，判定它是不是 CMD81 认可的物品工具。
func (s *WearService) qualityBoxToolRule(template uint32) (qualityBoxToolRule, error) {
	if s.AvatarRecastLoot == nil {
		return qualityBoxToolRule{}, fmt.Errorf("物品工具规则源未装载")
	}
	item, known := s.AvatarRecastLoot.Items[template]
	if !known || item.Kind != "stackable" {
		return qualityBoxToolRule{}, fmt.Errorf("槽位里的物品不在可堆叠索引里")
	}
	script, err := s.AvatarRecastLoot.ItemScript(template)
	if err != nil {
		return qualityBoxToolRule{}, fmt.Errorf("读不到该物品的源脚本")
	}
	sections := sourceSections(script.Cells)
	rule := qualityBoxToolRule{path: script.Path}
	levels := sections["[mod attr available level]"]
	isTool := len(levels) > 0
	if !isTool {
		for _, cell := range sections["[action type]"] {
			if cell.Type == 6 && strings.Contains(cell.Text, "kaleido") {
				isTool = true
				break
			}
		}
	}
	if !isTool {
		return rule, fmt.Errorf("该物品不是装备属性调整工具")
	}
	if len(levels) >= 2 && levels[0].Type == 0 && levels[1].Type == 0 {
		rule.hasLevels, rule.minLevel, rule.maxLevel = true, levels[0].Value, levels[1].Value
	}
	for _, cell := range sections["[unused rarity]"] {
		if cell.Type == 0 {
			rule.unusedRarity = append(rule.unusedRarity, cell.Value)
		}
	}
	return rule, nil
}

// qualityBoxMaterial 在背包堆叠区按槽位取材料（槽位 0/1 是金币/代币，不能当工具）。
func (b Bag) qualityBoxMaterial(slot uint16) (BagItem, int, error) {
	if slot < 2 {
		return BagItem{}, 0, fmt.Errorf("材料槽位无效：%d", slot)
	}
	for i, item := range b.Items {
		if item.Slot != slot {
			continue
		}
		if item.Amount == 0 || item.Template == 0 {
			return BagItem{}, 0, fmt.Errorf("材料槽位是空的")
		}
		return item, i, nil
	}
	return BagItem{}, 0, fmt.Errorf("材料不在这个角色的背包里")
}

// qualityBoxSeed 摇一个落在「已取证的 LCG 分支」内的种子。
//
// 上界由 protocol.ResetItemAttrSeedCeiling 给出：客户端在预留区（999999894..999999991）
// 和定值表（999999993 起）里不走 LCG 分支，种子落进去渲染结果不可预期。
func qualityBoxSeed() (uint32, error) {
	span := big.NewInt(int64(protocol.ResetItemAttrSeedCeiling - protocol.ResetItemAttrSeedFloor + 1))
	n, err := rand.Int(rand.Reader, span)
	if err != nil {
		return 0, err
	}
	return protocol.ResetItemAttrSeedFloor + uint32(n.Uint64()), nil
}
