package gamewire

import (
	"dnflocal/internal/characters"
	"encoding/binary"
)

// CMD160 应答里的"结果类型"([rbp-0x40])。客户端只认这两个值:
// 1 = 逐条结果(交给结果窗 0x563);2 = 只弹一条系统提示。
const (
	UsedBoosterResultItems   = 1
	UsedBoosterResultMessage = 2
)

// usedBoosterRowBytes 是一行结果的线上长度:u32 模板 + u32 数量 + u8 + u8 + u32 + u8。
// 客户端把它读进一个 0x14 字节的结构再按模板去重累加数量(packet_reads.py 的第 7~12 次读)。
const usedBoosterRowBytes = 15

// UsedBooster 是 CMD160(ENUM_CMDPACKET_USE_BOOSTER_ITEM)"开箱"的成功应答体。
//
// 取证:处理器 0x1456EE4F0 在类 1 成功字节之后按固定顺序读 12 个字段
// (`packet_reads.py function-1456ee4f0.asm` 逐条列出,共 6 个头字段 + 每行 6 个):
//
//	u16  结果码        → [rsp+0x68]  0 = 正常;非 0 走 0x76 专码分支,其余值交给 0x1456f5960
//	u32  使用物模板号   → [rsp+0x6c]  与客户端记着的"正在开的那件"比对(0x1470a0dc0 比 [obj+0x428]/[obj+0x42c]),
//	                                  并作为物品定义查询的键(0x14044db50)
//	u16  使用物所在格号 → [rsp+0x64]  同一处比对;命中后取该格界面单元(0x145f62050)清格
//	u32  提示参数      → [rbp-0x58]  只在结果码 == 0x76 时作为提示文案参数,平时读都不用
//	u32  结果类型      → [rbp-0x40]  UsedBoosterResultItems / UsedBoosterResultMessage
//	u16  行数          → [rsp+0x58]  行循环上界
//	每行:u32 模板号 + u32 数量 + u8 + u8 + u32 + u8
//
// 这里必须传**使用掉的那件**(模板号 + 格号),不是奖励:客户端拿这对值去比对它自己记着的
// 开箱目标,对不上就整段跳过(2026-09-16 实测:传奖励模板时箱子既不消耗也不刷新背包,
// 且行内数量字段错位,结果窗显示的数量是随机的)。
//
// 行内数量传**这次开出的数量**(characters.BoosterGranted.Count),不能传落位后那一摞的总数:
// 实测背包里已有同种物品时,传总数会让结果窗显示"×2"而实际只开出 1 个。
//
// 行内后四个字段(u8/u8/u32/u8)在整条链路上只被写进结果窗条目
// (0x1419bb570 的 (parent, 模板, 包成半字节的那一字节, row+0xc, row+0x10, 数量, ...)),
// 没有能反推语义的线索,所以发中性值 0:图标与名称本来由客户端自己查物品定义得到,
// 不替它编数据。
func UsedBooster(slot uint16, used uint32, rewards []characters.BoosterGranted) []byte {
	b := make([]byte, 0, 20+usedBoosterRowBytes*len(rewards))
	b = append(b, 1)
	b = binary.LittleEndian.AppendUint16(b, 0)
	b = binary.LittleEndian.AppendUint32(b, used)
	b = binary.LittleEndian.AppendUint16(b, slot)
	b = binary.LittleEndian.AppendUint32(b, 0)
	b = binary.LittleEndian.AppendUint32(b, UsedBoosterResultItems)
	b = binary.LittleEndian.AppendUint16(b, uint16(len(rewards)))
	for _, r := range rewards {
		b = binary.LittleEndian.AppendUint32(b, r.Template)
		b = binary.LittleEndian.AppendUint32(b, r.Count)
		b = append(b, 0, 0)
		b = binary.LittleEndian.AppendUint32(b, 0)
		b = append(b, 0)
	}
	return b
}
