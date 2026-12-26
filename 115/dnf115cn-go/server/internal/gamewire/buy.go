package gamewire

import (
	"dnflocal/internal/characters"
	"encoding/binary"
)

// BoughtItem 是当前 CMD21(ENUM_CMDPACKET_BUY_ITEM,gold 回包)的成功应答体。
//
// 取证:处理器 0x1456B7F00(注册点 0x1456F3C7E,registrations-all.json 里
// id 21 command → 0x1456b7f00)。类 1 分发的成功字节由分发器消费并以 dl 传入
// (开头 `movzx r12d, dl` 后 `test dl,dl; je <失败分支>`,与出售处理器 0x1456E4FF0
// 的 `movzx r12d, dl` 同一约定),所以正文从成功字节之后开始,按读序是:
//
//	u32 成交后金币总额      → 0x1456b826d 取该值调 0x145f62f40 单例 vtbl[0xd8](值, 1)
//	u32 保留货币槽2余额     → 0x1456b828b，经145f62f20取table+0x10；不是金币副本
//	u32 未使用             → [rbp+0x30] 读入后全函数只此一处,没有任何消费点
//	u32 当前点券余额        → 0x1456b829d 写14f9c24d8，与NOTI53的145755afa相同
//	u32 商店购买计数        → 0x1456b8c04 参与商店购买计数(0x14531f6e0/0x14531df80)
//	212 字节物品记录        → 0x147244330 原样读入,构造物品对象并插入背包
//	u8  行数 N
//	N × (u32, u32, u16)    → 逐条读入追加(0x1456b8170 循环,每轮读两个 u32 与一个 u16)
//	u32 购买计数           → 0x1456b8c10 起参与商店购买计数
//	u16 购买计数(短)       → 0x1456b8c0c 起同上
//
// 本版本只发一件成交装备/一次可堆叠合并:金币填成交后的钱包总额,物品记录用存档里
// 真实入库的那一格(含堆叠数量),其余计数一律 0(即"本次没有额外的购买计数变化"),
// 不编造商店限购数据。
func BoughtItem(gold uint32, item characters.Item, secondary, cera uint32) []byte {
	record := StoredItemRecord(item)
	p := binary.LittleEndian.AppendUint32([]byte{1}, gold)
	p = binary.LittleEndian.AppendUint32(p, secondary)
	p = binary.LittleEndian.AppendUint32(p, 0)
	p = binary.LittleEndian.AppendUint32(p, cera)
	p = binary.LittleEndian.AppendUint32(p, 0)
	p = append(p, record[:]...)
	p = append(p, 0)                           // 额外行数 0
	p = binary.LittleEndian.AppendUint32(p, 0) // 购买计数
	p = binary.LittleEndian.AppendUint16(p, 0) // 购买计数(短)
	return p
}
