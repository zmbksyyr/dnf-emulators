package admin

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"dfolauncher/gm/internal/servercompat/game/protocol"
	"dfolauncher/gm/internal/servercompat/inventory"
	"dfolauncher/gm/internal/servercompat/storage"
	"encoding/binary"
	"encoding/json"
	"fmt"
	"strings"
	"time"
)

// record[10] 的低 5 位保存强化/增幅等级，因此可表达 0..31；高 3 位保留给再封装次数。
//
// 锻造（Refine）**不用这个上限**：它的等级在另一个格子里，上限由服务端的
// `configs/refine.json` 的 max_level 决定（见 refine_rules.go 的 RefineMaxLevel）。
const maxEquipmentInstanceLevel = 31

// instance_mode 是「强化 / 增幅」这个**共用槽位**的选择器（偏移 10 的低五位）。
//
// ★ 锻造（Refine）**不是**方式之一：它写在另一个格子里（record_offset，本服 76，由服务端
// `configs/refine.json` 读），与偏移 10 的低五位毫无关系。业主核定：
// 「强化锻造是可以共存的，增幅和强化不可以共存」—— 所以锻造是**正交的可选字段**
// RefineLevel，可以和 reinforce/amplify 同时出现在一行里（强化 +12 且锻造 +8）。
//
//   - reinforce：写偏移 10 低五位 = Level；
//   - amplify  ：写偏移 10 低五位 = Level、偏移 19 = AmplifyType、偏移 20 = 红字数值；
//   - ""       ：不写强化/增幅那一格，这一行只能是「纯锻造」（必须给 RefineLevel）；
//   - "refine" ：**旧式简写**，等价于「纯锻造」，等级写在 Level 上（保留是为了让本次改动前
//     写下的回执与手工调用继续可用，见 validateEquipmentInstanceItem 的说明）。
//
// 强化与增幅**不可能共存**：两者共用偏移 10 的低五位，而 instance_mode 只能取一个值。
// 想混装只有两种写法，都会被逐行拒绝（见 validateEquipmentInstanceItem）。
const (
	instanceModeReinforce = "reinforce"
	instanceModeAmplify   = "amplify"
	instanceModeRefine    = "refine"
)

// maxEquipmentInstanceBatch 与 /api/grant 的"单次最多 100 种物品"对齐。
// 真正的容量限制是装备背包（configs/inventory.next29.json 的 equipment_slots [9,64]），
// 满了会在事务里整批报错，不会只写一半。
const maxEquipmentInstanceBatch = 100

// EquipmentInstanceItem 是一行装备实例参数：一件装备 + 它自己的方式/等级/属性 + 可选的锻造等级。
//
// AmplifyValue 用指针是为了区分「调用方没给」和「调用方显式给 0」——
// 没给时 GM 按服务端的「摇值即等级」规则推导红字数值（见 amplifyValueForLevel），
// 给了就以调用方为准（复刻「书摇 3~6、后来升到更高」这种升级过的装备时必须这样给）。
type EquipmentInstanceItem struct {
	Template     uint32 `json:"template"`
	Mode         string `json:"instance_mode"`
	Level        byte   `json:"level"`
	AmplifyType  byte   `json:"amplify_type"`
	AmplifyValue *int   `json:"amplify_value"`
	// RefineLevel 是**正交**的可选锻造等级（0..服务端 configs/refine.json 的 max_level）。
	//
	// 它可以与 reinforce / amplify **同时**出现：一件「强化 +12 且锻造 +8」的武器就是
	// instance_mode=reinforce + level=12 + refine_level=8。依据是服务端自己的写入路径：
	//   - 锻造只写 BagEquipment.Refine 与行内 record_offset 那一格
	//     （internal/inventory/refine.go:172-180）；
	//   - 强化/增幅只写偏移 10 的低五位（与增幅的 19/20）（internal/inventory/amplify.go:411-413）；
	//   - 服务端的锻造判定（refine.go:218-236）只看「是不是装备、是不是武器、有没有到上限」，
	//     增幅判定（amplify.go:364-384）只看「有没有红字 / 是不是 0 强化 / 黄金书属性是否重复」，
	//     两边都**没有任何**互相排斥的检查 —— 所以增幅 + 锻造同样是服务端允许的组合，GM 也允许。
	//
	// 用指针是为区分「调用方没给锻造」和「显式给 0」：给了就写（0 也是一个被明确要求的等级），
	// 没给就一个字节都不动。instance_mode=refine 的旧式简写不要再给这个字段：等级只有一个来源。
	RefineLevel *int `json:"refine_level"`
}

// EquipmentInstanceRequest 是 GM 弹窗提交的单件装备实例参数。
// 内嵌 EquipmentInstanceItem 让 JSON 保持原有的扁平字段（template/instance_mode/...）。
type EquipmentInstanceRequest struct {
	ID        string `json:"id"`
	Account   int64  `json:"account"`
	Character int64  `json:"character"`
	Reason    string `json:"reason"`
	EquipmentInstanceItem
}

// EquipmentInstanceBatchRequest 是一次提交多件装备实例（列表内逐行改强化/增幅）。
type EquipmentInstanceBatchRequest struct {
	ID        string                  `json:"id"`
	Account   int64                   `json:"account"`
	Character int64                   `json:"character"`
	Reason    string                  `json:"reason"`
	Items     []EquipmentInstanceItem `json:"items"`
}

// EquipmentInstanceReceipt 是单件实例发放回执，同时写入 admin_grants 审计。
type EquipmentInstanceReceipt struct {
	Grant       string `json:"grant"`
	Template    uint32 `json:"template"`
	Slot        uint16 `json:"slot"`
	Mode        string `json:"mode"`
	Level       byte   `json:"level"`
	AmplifyType byte   `json:"amplify_type,omitempty"`
	// AmplifyValue 是这一次写进记录偏移 20 的红字数值（显式 0 也会出现）。
	AmplifyValue *byte `json:"amplify_value,omitempty"`
	// AmplifyValueWritten 明确回执"这一次到底有没有写红字数值那一格"，
	// 免得界面把"没写"显示成一个像模像样的数值（锻造回执里不出现）。
	AmplifyValueWritten bool `json:"amplify_value_written,omitempty"`
	// AmplifyValueDerived 说明这个红字数值是**GM 按增幅等级推导**出来的
	// （调用方没显式给 amplify_value）。界面据此显示"自动写入"而不是"你给的值"。
	AmplifyValueDerived bool `json:"amplify_value_derived,omitempty"`
	// RefineLevel 是这一行写进服务端权威字段（BagEquipment.Refine）的锻造等级。
	// 它是**正交字段**：mode=reinforce/amplify 的行照样可能有它（强化 +12 且锻造 +8），
	// 界面据此把锻造与方式分开显示，而不是把锻造当成第三种"方式"。不锻造的行字段不出现。
	RefineLevel *byte `json:"refine_level,omitempty"`
	// RefineOffset 是锻造等级写进的装备行偏移；-1 表示只写了服务端权威状态字段 refine
	// （配置里的 record_offset 越界，行内那一格没有写入者，与服务端 RefineRecordOffset() 同语义）。
	// 用指针是为了让"这一行不锻造"（字段不出现）与"写了偏移 0"（配置写歪了，也必须说出来）能区分：
	// 偏移 0 落在槽位字节上，静默地把它当成"没写"是最不该有的那种回执。
	RefineOffset *int `json:"refine_offset,omitempty"`
	// RefineStateWritten 说明服务端权威字段（BagEquipment.Refine）写了没有：
	// 服务端的锻造判定以它为准，行内那一格只是给客户端渲染的镜像。
	RefineStateWritten bool `json:"refine_state_written,omitempty"`
}

// EquipmentInstanceBatchReceipt 是批量发放回执：每行一条，顺序与请求一致。
type EquipmentInstanceBatchReceipt struct {
	Grant string                     `json:"grant"`
	Items []EquipmentInstanceReceipt `json:"items"`
}

// amplifyTypeLabels 是客户端记录的 4 种增幅属性（1..4）。
var amplifyTypeLabels = [5]string{"", "体力", "精神", "力量", "智力"}

func amplifyTypeLabel(t byte) string {
	if t >= 1 && int(t) < len(amplifyTypeLabels) {
		return amplifyTypeLabels[t]
	}
	return "未知属性"
}

// rowPrefix 给批量发放的报错定位行号；row<=0 表示单件请求，不带行号前缀。
func rowPrefix(row int) string {
	if row > 0 {
		return fmt.Sprintf("第 %d 行：", row)
	}
	return ""
}

// instanceModeName 把方式译成中文，只用于报错与审计文案。
func instanceModeName(mode string) string {
	switch mode {
	case instanceModeAmplify:
		return "增幅"
	case instanceModeRefine:
		return "锻造"
	case instanceModeReinforce:
		return "强化"
	case "":
		// instance_mode 留空 = 只写锻造那一格（强化/增幅的等级字段没给）。
		return "纯锻造（没有方式）"
	}
	return mode
}

// refineLevelToWrite 返回这一行要写的锻造等级；nil 表示这一行与锻造无关。
//
// 锻造等级有两个来源：旧式简写 instance_mode=refine 的 Level，以及正交的可选字段 RefineLevel。
// 校验、写入、回执、审计文案四条路径都走这一个函数，保证它们看到的是同一个数
// （两处各算一遍就是"回执说锻造 +8、字节写的是别的"这种最难查的分叉）。
func refineLevelToWrite(it EquipmentInstanceItem) *int {
	if it.Mode == instanceModeRefine {
		level := int(it.Level)
		return &level
	}
	return it.RefineLevel
}

// validateRefineLevelValue 校验锻造等级：上限来自服务端 `configs/refine.json` 的 max_level，
// 规则没装载就整体拒绝 —— 猜一个上限等于把玩家的装备写成服务端不认的状态。
func validateRefineLevelValue(row int, template uint32, level int) error {
	max := RefineMaxLevel()
	if max <= 0 {
		return fmt.Errorf("%s装备 %d 不能发放锻造等级：服务端 configs/refine.json 未装载，取不到等级上限与行内偏移", rowPrefix(row), template)
	}
	// 服务端存锻造等级的字段是 byte（internal/inventory/equipment.go:128 的 BagEquipment.Refine），
	// 行内那一格也是 byte。配置万一写成 max_level > 255，就按 byte 收口：
	// 让超出的等级在这里报错，而不是 byte(300) 静默截断成 44。
	if max > 0xff {
		max = 0xff
	}
	if level < 0 || level > max {
		return fmt.Errorf("%s装备 %d 的锻造等级必须在 0 到 %d 之间（服务端上限 +%d）", rowPrefix(row), template, max, max)
	}
	return nil
}

// validateEquipmentInstanceItem 校验一行实例参数。row 为 0 时按单件请求报错（无行号）。
//
// 沿用原有全部校验，并且**不做任何静默推断**：属性与方式不匹配、等级越界都直接报错。
// 锻造的上限不在这里写死：它来自服务端 `configs/refine.json` 的 max_level
// （服务端 internal/inventory/refine.go:86-92），规则没装载就整体拒绝锻造发放 ——
// 猜一个上限等于把玩家的装备写成服务端不认的状态。
//
// ★ 强化与增幅为什么不可能共存：两者共用装备行偏移 10 的低五位，而 instance_mode 只能取一个值，
// 所以 API 上**表达不了**「一行同时强化和增幅」。能写出来的两种"混装"都会被逐行拒绝：
//  1. instance_mode=reinforce 却带 amplify_type/amplify_value（那是在说增幅的事）；
//  2. 选了 amplify 却没有增幅属性（amplify_type 必须 1..4）—— 增幅槽位缺了属性就落不下去。
//
// 这两条加上"方式只有一个值"，把每一个想在一行里同时强化与增幅的写法都挡在写库之前。
func validateEquipmentInstanceItem(row int, it EquipmentInstanceItem) error {
	if it.Template == 0 {
		return fmt.Errorf("%s装备模板无效", rowPrefix(row))
	}
	switch it.Mode {
	case instanceModeReinforce, instanceModeAmplify:
		if it.Level > maxEquipmentInstanceLevel {
			return fmt.Errorf("%s装备 %d 的强化/增幅等级必须在 0 到 31 之间", rowPrefix(row), it.Template)
		}
	case instanceModeRefine:
		// 旧式简写：Level 就是锻造等级；再给 refine_level 就是同一件事有两个来源。
		if it.RefineLevel != nil {
			return fmt.Errorf("%s装备 %d 已用 instance_mode=refine 的 level 表达锻造等级，不要再给 refine_level（同一件事只能有一个来源；要用正交写法就改成 instance_mode=reinforce/amplify + refine_level）", rowPrefix(row), it.Template)
		}
	case "":
		// 方式留空 = 不写强化/增幅那一格；这时必须至少给了锻造，否则这一行没有任何实例参数。
		if it.RefineLevel == nil {
			return fmt.Errorf("%s装备 %d 的实例类型无效（只能是强化、增幅或锻造）：没有给 instance_mode，也没有给 refine_level", rowPrefix(row), it.Template)
		}
		if it.Level != 0 {
			return fmt.Errorf("%s装备 %d 没有给 instance_mode（不写强化/增幅那一格）时不能带 level：那是强化/增幅的等级，会被静默丢掉", rowPrefix(row), it.Template)
		}
	default:
		return fmt.Errorf("%s装备 %d 的实例类型无效（只能是强化、增幅或锻造）", rowPrefix(row), it.Template)
	}
	if it.Mode == instanceModeAmplify {
		if it.AmplifyType < 1 || it.AmplifyType > 4 {
			return fmt.Errorf("%s装备 %d 的增幅类型必须是 1 到 4（体力/精神/力量/智力）", rowPrefix(row), it.Template)
		}
	} else if it.AmplifyType != 0 {
		// 强化/锻造没有属性这一说：调用方传了就是参数装错了，宁可报错也不悄悄丢掉。
		return fmt.Errorf("%s装备 %d 是%s，不能带增幅类型", rowPrefix(row), it.Template, instanceModeName(it.Mode))
	}
	if it.AmplifyValue != nil {
		if it.Mode != instanceModeAmplify {
			return fmt.Errorf("%s装备 %d 是%s，不能带红字数值", rowPrefix(row), it.Template, instanceModeName(it.Mode))
		}
		if *it.AmplifyValue < 0 || *it.AmplifyValue > 255 {
			return fmt.Errorf("%s装备 %d 的红字数值必须在 0 到 255 之间", rowPrefix(row), it.Template)
		}
	}
	// 锻造与方式正交：无论哪一种方式（含留空与简写）都可以顺带写它，给了就校验。
	if level := refineLevelToWrite(it); level != nil {
		if err := validateRefineLevelValue(row, it.Template, *level); err != nil {
			return err
		}
	}
	return nil
}

// checkRefineTarget 核对目标能不能锻造：服务端只允许武器。
//
// 逐条对齐 internal/inventory/refine.go:218-229：
//   - 目录里取不到 `[equipment type]` ⇒ "目标不是装备"（服务端 RefusalEquipment）；
//   - 首格不是 "[weapon]" ⇒ dstr 35128 "Items that are not weapons cannot be refined."
//     对应的中文拒绝（服务端 RefusalLimit）。
//
// 装备目录没装载时**拒绝**而不是放行：没有目录就无法证明它是武器，
// 而锻造等级一格写歪的代价是玩家装备上多一个来历不明的数字。
func checkRefineTarget(gear *inventory.EquipmentCatalog, template uint32) error {
	if gear == nil {
		return fmt.Errorf("装备目录未加载，无法核对是否武器（不能凭空发放锻造等级）")
	}
	d, err := gear.Definition(template)
	if err != nil {
		return err
	}
	kind := d.Fields["[equipment type]"]
	if len(kind) == 0 {
		return fmt.Errorf("目标不是装备")
	}
	if kind[0].Text != "[weapon]" {
		return fmt.Errorf("只有武器可以锻造（当前是 %s）", kind[0].Text)
	}
	return nil
}

// instanceLabel 是审计原因里的一行说明，例如「增幅 +10 力量」「锻造 +8」「强化 +12 且 锻造 +8」。
//
// 锻造与方式正交：同一件武器上的强化与锻造必须**都**出现在标签里，
// 否则一条「强化 +12」会把这件武器的锻造等级在审计原因里悄悄盖掉。
func instanceLabel(it EquipmentInstanceItem) string {
	label := ""
	switch it.Mode {
	case instanceModeAmplify:
		label = fmt.Sprintf("增幅 +%d %s", it.Level, amplifyTypeLabel(it.AmplifyType))
	case instanceModeReinforce:
		label = fmt.Sprintf("强化 +%d", it.Level)
	case instanceModeRefine:
		label = fmt.Sprintf("锻造 +%d", it.Level)
	}
	if it.Mode == instanceModeRefine {
		return label
	}
	if it.RefineLevel != nil {
		if label == "" {
			return fmt.Sprintf("锻造 +%d", *it.RefineLevel)
		}
		return fmt.Sprintf("%s 且 锻造 +%d", label, *it.RefineLevel)
	}
	return label
}

// defaultInstanceReason 生成默认审计原因：按「模式+等级+属性」归并计数，最多列 4 组。
func defaultInstanceReason(items []EquipmentInstanceItem) string {
	order := make([]string, 0, len(items))
	counts := map[string]int{}
	for _, it := range items {
		label := instanceLabel(it)
		if _, ok := counts[label]; !ok {
			order = append(order, label)
		}
		counts[label]++
	}
	parts := make([]string, 0, 4)
	for i, label := range order {
		if i == 4 {
			parts = append(parts, fmt.Sprintf("等 %d 种", len(order)))
			break
		}
		parts = append(parts, fmt.Sprintf("%s ×%d", label, counts[label]))
	}
	return "GM 装备实例：" + strings.Join(parts, "；")
}

// amplifyValueForLevel 由增幅等级推导红字初始值（记录偏移 20）。
//
// 依据是**服务端自己的写入路径**，不是 GM 的猜测：
//   - 打红字时，增幅书按脚本 `[amplification random value]` 加权表摇出的那个数值**同时**
//     落进偏移 20（红字数值）与偏移 10 的低五位（增幅等级）：
//     internal/inventory/amplify.go:303-313（redValue = value; level = applyGrimoireLevel(row, value)）
//     与 :411-413（row[amplifyTypeOffset] = r.Type; row[amplifyValueOffset] = redValue）；
//     服务端用例 internal/inventory/amplify_apply_test.go:119-129 钉住了「摇到 10 ⇒ 等级 10 且偏移 20 = 10」。
//   - 唯一例外是纯净增幅书：只写类型、不写数值，等级与偏移 20 都是 0（amplify.go:303-309）。
//
// ⇒ **一件刚打上红字的装备恒有 偏移20 == 偏移10 低五位 == 等级**。GM 发的正是新装备，
// 所以按这条规则派生；等级 0（纯净书那种"增幅 +0、不显示红字数值"）自然得到 0，同一个公式。
//
// ★ 派生不出来的那部分（必须显式给 amplify_value）：
// 增幅升级（NPC Klonter）只改偏移 10 的低五位、**绝不动** 19/20
// （internal/inventory/amplify_upgrade_test.go:124-145 就是钉这一条），
// 所以"书摇 5、后来升到 +12"的装备偏移 20 是 5 而不是 12 ——
// 这个数只有知道玩家当时用的哪本书才拿得到（书是道具、随机表在道具脚本上），
// GM 发的是装备、无从得知，只能由调用方显式提供。
func amplifyValueForLevel(level byte) byte {
	return level
}

// applyEquipmentInstanceRecord 只改已取证的实例字段，并保留装备身份头。
//
// 偏移全部来自服务端（GM 不发明字节）：
//   - out[10] 低 5 位是强化/增幅共用的等级（internal/inventory/amplify.go:25-43），
//     高 3 位是再封装次数，必须保留；
//   - out[19] 是增幅属性、out[20] 是红字数值（amplify.go:19-27 与 :411-413）；
//   - out[RefineRecordOffset()] 是锻造等级：偏移本身由服务端从 `configs/refine.json`
//     的 record_offset 读（internal/inventory/refine.go:46-53、:94-103），
//     写入方式见 :172-180 的 setRefineLevel。
//
// ★ 方式与锻造**正交**，两步写、互不越界：
//  1. 先按 instance_mode 写强化/增幅那一格（"" 与 "refine" 都不写它）；
//  2. 再按 refineLevelToWrite 写锻造那一格 —— 强化 +12 且锻造 +8 就是两步都走。
//
// 服务端依据（业主核定「强化锻造可以共存」）：refine.go:172-180 只写 row[offset] 与
// BagEquipment.Refine，amplify.go:411-413 只写 19/20/10，两边不重叠；
// refine.go:218-236 的锻造校验与 amplify.go:364-384 的增幅校验都没有互相排斥的分支。
func applyEquipmentInstanceRecord(record []byte, slot uint16, template uint32, it EquipmentInstanceItem, gear *inventory.EquipmentCatalog) ([]byte, error) {
	if len(record) != protocol.CurrentItemRecordSize {
		return nil, fmt.Errorf("装备实例记录必须是 %d 字节", protocol.CurrentItemRecordSize)
	}
	if slot == 0 {
		return nil, fmt.Errorf("装备实例槽位无效")
	}
	if err := validateEquipmentInstanceItem(0, it); err != nil {
		return nil, err
	}
	if template == 0 {
		return nil, fmt.Errorf("装备模板无效")
	}

	out := append([]byte(nil), record...)
	binary.LittleEndian.PutUint16(out[0:2], slot)
	binary.LittleEndian.PutUint32(out[2:6], template)
	switch it.Mode {
	case instanceModeAmplify:
		out[10] = out[10]&0xe0 | (it.Level & 0x1f)
		out[19] = it.AmplifyType
		out[20] = amplifyValueForLevel(it.Level)
		if it.AmplifyValue != nil {
			// 显式给的值优先（复刻升级过的装备时必须走这条路）。
			out[20] = byte(*it.AmplifyValue)
		}
	case instanceModeReinforce:
		out[10] = out[10]&0xe0 | (it.Level & 0x1f)
	case instanceModeRefine, "":
		// 纯锻造：方式那一格一个字节都不碰（out[10] 的低五位、19、20 全保留）。
	default:
		return nil, fmt.Errorf("装备 %d 的实例类型无效（只能是强化、增幅或锻造）", template)
	}
	if level := refineLevelToWrite(it); level != nil {
		if err := checkRefineTarget(gear, template); err != nil {
			return nil, err
		}
		if off := RefineRecordOffset(); off >= 0 {
			out[off] = byte(*level)
		}
		// off < 0：配置里的偏移越界，只写服务端权威状态字段（与 setRefineLevel 同语义），
		// 回执里用 refine_offset = -1 说清楚"行内那一格没写"。
	}
	return out, nil
}

// newInstanceReceipt 组装单行回执（含"红字数值是怎么来的"与"锻造写了哪几格"）。
//
// 锻造是正交字段，所以它不再挂在 mode 分支里：只要这一行写了锻造，无论方式是强化还是增幅，
// 回执都会带上 refine_level / refine_offset / refine_state_written（界面据此显示两件事）。
func newInstanceReceipt(grant string, slot uint16, it EquipmentInstanceItem) EquipmentInstanceReceipt {
	r := EquipmentInstanceReceipt{
		Grant: grant, Template: it.Template, Slot: slot,
		Mode: it.Mode, Level: it.Level, AmplifyType: it.AmplifyType,
	}
	if it.Mode == instanceModeAmplify {
		value := amplifyValueForLevel(it.Level)
		if it.AmplifyValue != nil {
			value = byte(*it.AmplifyValue)
		} else {
			r.AmplifyValueDerived = true
		}
		r.AmplifyValue = &value
		r.AmplifyValueWritten = true
	}
	if level := refineLevelToWrite(it); level != nil {
		value := byte(*level)
		offset := RefineRecordOffset()
		r.RefineLevel = &value
		r.RefineOffset = &offset
		r.RefineStateWritten = true
	}
	return r
}

// ApplyEquipmentInstanceBatch 把多件装备的生成与各自的实例字段放进**同一笔** GM 审计事务。
//
// 整批语义与 /api/grant 一致：任何一行不合法（参数或背包空间）都在写库前整批拒绝，
// 不会出现"前几件已经进背包、后面的行报错"的半成品；报错信息带行号与装备模板，
// 让列表界面能直接指出是哪一行。
func (s *Service) ApplyEquipmentInstanceBatch(ctx context.Context, req EquipmentInstanceBatchRequest) (EquipmentInstanceBatchReceipt, bool, error) {
	var out EquipmentInstanceBatchReceipt
	if s == nil || s.Store == nil || s.Awarder == nil {
		return out, false, fmt.Errorf("装备实例发放服务未配置")
	}
	if req.Account <= 0 || req.Character <= 0 {
		return out, false, fmt.Errorf("装备实例发放参数无效")
	}
	if len(req.Items) == 0 {
		return out, false, fmt.Errorf("没有要发放的装备实例")
	}
	if len(req.Items) > maxEquipmentInstanceBatch {
		return out, false, fmt.Errorf("单次最多发放 %d 件装备实例", maxEquipmentInstanceBatch)
	}

	// 先把每一行都校验完再动数据库：一次把所有问题行报出来，方便在列表里逐行改。
	rowOf := func(i int) int {
		if len(req.Items) == 1 {
			return 0
		}
		return i + 1
	}
	var problems []string
	for i, it := range req.Items {
		if err := validateEquipmentInstanceItem(rowOf(i), it); err != nil {
			problems = append(problems, err.Error())
			continue
		}
		// 锻造只允许武器：装备目录是现成的只读数据，放在事务前核对，
		// 这样"第 3 行不是武器"能在写库前一次报出来（而不是发到一半才失败）。
		// 锻造是正交字段：只要这一行写了锻造就核对，不管方式是强化、增幅还是纯锻造 ——
		// 漏掉一条路径的代价是「整批发出去、其中一件非武器带着锻造等级」。
		if refineLevelToWrite(it) != nil {
			if err := checkRefineTarget(s.equipmentCatalog(), it.Template); err != nil {
				problems = append(problems, fmt.Sprintf("%s装备 %d：%v", rowPrefix(rowOf(i)), it.Template, err))
			}
		}
	}
	if len(problems) > 0 {
		return out, false, fmt.Errorf("装备实例参数无效：%s", strings.Join(problems, "；"))
	}

	if req.ID == "" {
		if len(req.Items) == 1 {
			req.ID = fmt.Sprintf("gm-instance-%d-%d", time.Now().UnixNano(), req.Items[0].Template)
		} else {
			req.ID = fmt.Sprintf("gm-instance-%d-batch%d", time.Now().UnixNano(), len(req.Items))
		}
	}
	if req.Reason == "" {
		req.Reason = defaultInstanceReason(req.Items)
	}

	grant := storage.Grant{
		ID: req.ID, AccountID: req.Account, Character: req.Character,
		Operator: s.Operator, Reason: req.Reason,
		Items: make([]storage.GrantItem, 0, len(req.Items)),
	}
	for _, it := range req.Items {
		grant.Items = append(grant.Items, storage.GrantItem{Template: it.Template, Amount: 1})
	}

	result, err := s.Store.ApplyManagedGrant(ctx, grant, func(_ dbx.Tx, current storage.Character) (json.RawMessage, json.RawMessage, error) {
		state := current.State
		slots := make([]uint16, 0, len(req.Items))
		for i, it := range req.Items {
			updated, award, err := s.Awarder.Grant(state, it.Template, 1)
			if err != nil {
				return nil, nil, fmt.Errorf("%s装备 %d：%w", rowPrefix(rowOf(i)), it.Template, err)
			}
			if len(award.Slots) != 1 {
				return nil, nil, fmt.Errorf("%s装备 %d 未生成唯一背包槽位", rowPrefix(rowOf(i)), it.Template)
			}
			state, slots = updated, append(slots, award.Slots[0])
		}
		bag, err := inventory.ReadBag(state)
		if err != nil {
			return nil, nil, err
		}
		receipts := make([]EquipmentInstanceReceipt, 0, len(req.Items))
		for i, it := range req.Items {
			index := -1
			for j := range bag.Equipment {
				if bag.Equipment[j].Slot == slots[i] && bag.Equipment[j].Template == it.Template {
					index = j
					break
				}
			}
			if index < 0 {
				return nil, nil, fmt.Errorf("%s装备 %d 不是普通背包装备，不能直接写入实例属性", rowPrefix(rowOf(i)), it.Template)
			}
			record := bag.Equipment[index].Record
			if len(record) == 0 {
				record = make([]byte, protocol.CurrentItemRecordSize)
			}
			record, err = applyEquipmentInstanceRecord(record, bag.Equipment[index].Slot, it.Template, it, s.equipmentCatalog())
			if err != nil {
				return nil, nil, fmt.Errorf("%s装备 %d：%w", rowPrefix(rowOf(i)), it.Template, err)
			}
			bag.Equipment[index].Record = record
			if level := refineLevelToWrite(it); level != nil {
				// ★ 服务端的**权威值**是 BagEquipment.Refine，不是行内字节：
				// 读等级时先看它（internal/inventory/refine.go:155-169），只有从没锻过的装备
				// 才回退到行内那一格；写等级时两者一起写（:171-180）。
				// 所以 GM 必须把状态字段也写上：只写行内字节的话，偏移一旦被校准过，
				// 服务端读到的等级就会是行内残留（或 0），而不是我们刚发的这个数。
				// 正交字段：强化/增幅行顺带写锻造时同样要写这一格。
				bag.Equipment[index].Refine = byte(*level)
			}
			receipts = append(receipts, newInstanceReceipt(req.ID, bag.Equipment[index].Slot, it))
		}
		updated, err := inventory.SaveBag(state, bag)
		if err != nil {
			return nil, nil, err
		}
		payload, err := json.Marshal(EquipmentInstanceBatchReceipt{Grant: req.ID, Items: receipts})
		return updated, payload, err
	})
	if err != nil {
		return out, false, err
	}
	if len(result.Receipt) > 0 {
		if err = json.Unmarshal(result.Receipt, &out); err != nil {
			return out, result.Applied, err
		}
	}
	if out.Grant == "" {
		out.Grant = req.ID
	}
	return out, result.Applied, nil
}

// ApplyEquipmentInstance 是单件入口：内部走批量那一笔事务，保证两条路径的校验与写法完全一致。
func (s *Service) ApplyEquipmentInstance(ctx context.Context, req EquipmentInstanceRequest) (EquipmentInstanceReceipt, bool, error) {
	var out EquipmentInstanceReceipt
	batch, applied, err := s.ApplyEquipmentInstanceBatch(ctx, EquipmentInstanceBatchRequest{
		ID: req.ID, Account: req.Account, Character: req.Character, Reason: req.Reason,
		Items: []EquipmentInstanceItem{req.EquipmentInstanceItem},
	})
	if err != nil {
		return out, false, err
	}
	if len(batch.Items) == 1 {
		out = batch.Items[0]
	}
	out.Grant = batch.Grant
	return out, applied, nil
}

// equipmentCatalog 返回 GM 装备目录（发放时本来就必须装载，见 main.go 的 Awarder 组装）。
// 目录缺失时返回 nil，调用方（checkRefineTarget）会据此拒绝，而不是跳过核对。
func (s *Service) equipmentCatalog() *inventory.EquipmentCatalog {
	if s == nil || s.Awarder == nil {
		return nil
	}
	return s.Awarder.Equipment
}

// 关于红字初始值（记录偏移 20，out[20]）——**服务端的取值规则是"摇值即等级"**：
//
//   - 值的来源是**增幅书脚本的 `[amplification random value]` 加权表**
//     （internal/inventory/amplify.go:55-86 的规则结构、:222-251 的摇值实现），
//     书是道具、表在道具脚本上，装备本身没有任何字段能推出它；
//     服务端策略 configs/pvf-enhancement-policy.json 里只有成功率与材料，没有这张表。
//   - 但**服务端落库时把同一个数值同时写进偏移 20 与偏移 10 的低五位（等级）**
//     （amplify.go:303-313 与 :411-413，用例 amplify_apply_test.go:119-129 钉住 10/10）。
//     所以一件**刚打上红字**的装备恒有 out[20] == 等级；纯净增幅书是唯一例外，两者都是 0
//     （amplify.go:303-309）。GM 发的就是新装备，于是按这条规则派生：见 amplifyValueForLevel。
//   - 派生不出来的只有"打完书之后升级过"的装备：增幅升级绝不动 19/20
//     （amplify_upgrade_test.go:124-145），那种装备的 out[20] 仍是当年摇出的数（3..6 / 8..13 / 8..12），
//     GM 无从得知玩家当时用的是哪本书。要复刻它只能由调用方显式给 amplify_value（会写进回执）。
