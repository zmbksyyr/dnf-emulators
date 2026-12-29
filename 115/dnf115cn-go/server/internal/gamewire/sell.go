package gamewire

import (
	"dnflocal/internal/characters"
	"encoding/binary"
)

// SoldItems 是 CMD22 (ENUM_CMDPACKET_SELL_ITEM) 的成功应答。
//
// 取证(本机隔离客户端 DNF.exe 55.9.19.0,处理器 CMDFUNC_ENUM_CMDPACKET_SELL_ITEM
// 0x1456e4ff0):
//   - 0x1456e50ea 读 u32 → 局部 [rbp-0x60],循环里用
//     0x1456e5149 myChar->vtbl[0xd8](该值, true) 一次性写回,循环外只读一次,
//     所以它是"成交后的金币总额",不是本次增量;
//   - 0x1456e50f7 读 u32 → 条目数 [rbp-0x78];
//   - 每条依次读 u8 空间、u16 格号、u32 数量;
//   - 0x1456e5449 取该格物品的堆叠数,若堆叠数 <= 本条数量就整格移除
//     (0x145f5d7d0),否则按数量扣减(vtbl[0xf8]);
//   - 0x1456e5a97 无论成功失败都调用 0x145e515e0(全局 0x14F07EB00, dl=0) 解开
//     SELL_ITEM 包锁。服务端不应答 CMD22 时这把锁一直是 1,
//     ItemSellConfirmWindow::sendSellItemPacket 0x146ba4210 与
//     MultiSellItemWindow::onClickSellBtn 0x146ba155b 都会在锁上直接静默返回,
//     这就是"装备没有办法出售"的成因。
func SoldItems(gold uint32, rows []characters.SoldItem) []byte {
	b := binary.LittleEndian.AppendUint32([]byte{1}, gold)
	b = binary.LittleEndian.AppendUint32(b, uint32(len(rows)))
	for _, r := range rows {
		b = append(b, r.Space)
		b = binary.LittleEndian.AppendUint16(b, r.Slot)
		b = binary.LittleEndian.AppendUint32(b, r.Quantity)
	}
	return b
}
