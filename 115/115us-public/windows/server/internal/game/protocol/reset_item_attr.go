package protocol

import (
	"encoding/binary"
	"fmt"
)

// CMD81 = ENUM_CMDPACKET_RESET_ITEM_ATTR：把「物品工具」用到装备上，重算装备的品级（稀有度）。
// 玩家侧的入口就是各类品级箱（青铜/白银/黄金/钻石品级箱、太初品级箱等），
// 客户端把「目标装备 + 材料箱」一起发过来，服务端回一个新的 Data 种子，客户端按种子摇品级。
//
// 反编译取证（交付用户更新包/20261021更新包/DFO.exe，ImageBase 0x140000000）：
//   - 发送方 0x145AE9DA0：装入目标槽位(u16)、模板(u32)、listType(u8)、材料槽(u16)、flag(u8)
//   - 接收方 0x145292FF0：先吃体首 u8 状态；失败分支跳 0x1452937D4 的错误码表
//   - 种子→品级 0x14A797E0：见 QualityGradeForSeed
//
// 请求负载（解密后的 body，15 字节）：
//
//	[0..1]   targetSlot     u16 LE  目标装备槽位
//	[2..5]   targetTemplate u32 LE  目标装备模板
//	[6]      listType       u8      目标所在容器（0=背包装备区，3=已穿戴）
//	[7..8]   materialSlot   u16 LE  品级箱在背包里的槽位
//	[9]      u8                 恒 0
//	[10]     flag           u8      工具类别（原样透传，服务端不据此放宽校验）
//	[11..14] u32                恒 0
//
// 成功回包（kind 1，体首 u8 由分发器吃掉）：
//
//	01 | slot(u16) | seed(u32) | mode(u16)
//
// mode 取值来自 0x145292FF0 的收尾分支：1 = 静默刷新并关窗（0x14429F190），
// 2/3/4 = 额外弹 dstr 1700「This item has been readjusted.」。
const (
	ResetItemAttrOpcode uint16 = 81

	resetItemAttrFields  = 0  // body 直接就是字段区（无会话前导）
	resetItemAttrBodyLen = 15 // 实机与反编译一致的定长

	// ResetItemAttrReservedBandMin/Max 是客户端另一段按尾偏移查表的预留区间；
	// 表体没有反编译取证，落进去渲染结果不可预期。
	ResetItemAttrReservedBandMin uint32 = 999999894
	ResetItemAttrReservedBandMax uint32 = 999999991

	// ResetItemAttrSeedFloor/Ceiling 界定服务端可随机取的种子区间。
	// 上界取预留区下界减一：区间既躲开上面的未取证表，也躲开 999999993 起的定值表。
	ResetItemAttrSeedFloor   uint32 = 1
	ResetItemAttrSeedCeiling uint32 = ResetItemAttrReservedBandMin - 1

	// ResetItemAttrMasterSeed 是太初/大师品级箱（10095991 一类）使用的固定顶级种子。
	// 取证：预览函数 0x144FB9890 在判定为大师箱时把种子写成 999999998，
	// 而定值表把 999999998 映射成品级 4。
	ResetItemAttrMasterSeed uint32 = 999999998
)

// CMD81 失败错误码 → 客户端 dstr 文案（跳转表在 0x1452937D4，字符串表 0x145293920 逐格解码）。
const (
	ResetItemAttrErrNoItems       uint16 = 4  // dstr 1695 "No items are available."
	ResetItemAttrErrSealSpent     uint16 = 13 // dstr 1696 封印次数已用尽
	ResetItemAttrErrBadTool       uint16 = 17 // dstr 1657 "An invalid item tool was used."
	ResetItemAttrErrAlreadySealed uint16 = 18 // dstr 1694 "This item is already sealed."
	ResetItemAttrErrNotEquipment  uint16 = 19 // dstr 1690 "Only equipment items can be inserted."
	ResetItemAttrErrNotEnoughMats uint16 = 22 // dstr 1661 "You do not have enough materials."
)

// ResetItemAttrModeReadjusted 让客户端弹 dstr 1700「This item has been readjusted.」。
// 取证：mode=1 只关窗不提示（0x14429F190），玩家看不到结果；2/3/4 都带提示，取 2。
const ResetItemAttrModeReadjusted uint16 = 2

// ResetItemAttrRequest 是 CMD81 的解析结果。
type ResetItemAttrRequest struct {
	Slot         uint16
	Template     uint32
	ListType     byte
	MaterialSlot uint16
	Flag         byte
}

// DecodeResetItemAttr 解析 CMD81 请求体。
func DecodeResetItemAttr(p []byte) (ResetItemAttrRequest, error) {
	var r ResetItemAttrRequest
	if len(p) < resetItemAttrBodyLen {
		return r, fmt.Errorf("品级箱请求长度不足：%d < %d", len(p), resetItemAttrBodyLen)
	}
	off := resetItemAttrFields
	r.Slot = binary.LittleEndian.Uint16(p[off : off+2])
	r.Template = binary.LittleEndian.Uint32(p[off+2 : off+6])
	r.ListType = p[off+6]
	r.MaterialSlot = binary.LittleEndian.Uint16(p[off+7 : off+9])
	r.Flag = p[off+10]
	if r.Template == 0 {
		return r, fmt.Errorf("品级箱请求没有有效的目标装备模板")
	}
	// 0=背包装备区、3=已穿戴；listType 7（宠物/秘宝空间）的 Data 段被实例键占用，不接受。
	if r.ListType != 0 && r.ListType != 3 {
		return r, fmt.Errorf("品级箱只支持背包(0)或穿戴栏(3)，收到容器 %d", r.ListType)
	}
	return r, nil
}

// ResetItemAttrReply 构造 CMD81 成功回包（kind 1）：`u8 1 | slot | seed | mode`。
func ResetItemAttrReply(slot uint16, seed uint32, mode uint16) []byte {
	p := []byte{1}
	p = binary.LittleEndian.AppendUint16(p, slot)
	p = binary.LittleEndian.AppendUint32(p, seed)
	return binary.LittleEndian.AppendUint16(p, mode)
}

// 客户端 0x14A797E0 的定值映射：这几个种子直接对应固定品级，不走随机数。
var resetItemAttrFixedGrades = map[uint32]byte{
	999999993: 1,
	999999995: 4,
	999999996: 2,
	999999998: 4, // 太初/大师品级箱强制顶级
	999999999: 3,
}

// QualityGradeForSeed 复现客户端「Data 种子 → 品级」的算法，供服务端日志与预览使用。
//
// 品级 0..4 对应 常见/高级/稀有/领主/太初（客户端按此着色与排序）。
// 两分支（来自 0x14A797E0 的反汇编）：定值表命中直接返回；其余按客户端 LCG
// （0x14662F300）取 100 分位，<20/<40/<60/<80 依次 0..4。
//
// ⚠️ `ResetItemAttrReservedBandMin..Max` 是客户端另有一段按尾偏移查表的预留区间，**表体没有反编译取证**；
// 服务端生成种子时上界取 `ResetItemAttrSeedCeiling`（预留区下界减一），两侧都排除，
// 所以这条路径不会用到。存量装备若落在该区间，日志里的品级仅作未知处理。
func QualityGradeForSeed(seed uint32) byte {
	if g, ok := resetItemAttrFixedGrades[seed]; ok {
		return g
	}
	if seed >= ResetItemAttrReservedBandMin && seed <= ResetItemAttrReservedBandMax {
		return 0
	}
	return byte(lcgPercent(seed) / 20)
}

const (
	lcgMultiplier uint64 = 0x41C64E6D
	lcgIncrement  uint64 = 0x3039
	lcgMask       uint64 = 0xFFFFFFFF
)

// lcgPercent 复现三次 LCG 迭代后拼接 10/10/11 位随机数、再对 100 取模的客户端算法。
func lcgPercent(seed uint32) uint32 {
	x1 := (uint64(seed)*lcgMultiplier + lcgIncrement) & lcgMask
	x2 := (x1*lcgMultiplier + lcgIncrement) & lcgMask
	x3 := (x2*lcgMultiplier + lcgIncrement) & lcgMask
	v := uint32((x3>>16)&0x3FF) | uint32((x2>>16)&0x3FF)<<10 | uint32((x1>>16)&0x7FF)<<20
	return v % 100
}
