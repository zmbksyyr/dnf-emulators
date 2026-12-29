package gamewire

import "encoding/binary"

// ShopPurchaseCounts 是 CMD707(ENUM_CMDPACKET_SHOP_PURCHASE_COUNT)的应答体。
//
// 布局完全来自本机隔离客户端 DNF.exe 55.9.19.0 的**接收处理器** `0x1456E8C80`
// (注册表:`{"kind":"command","id":707,"handler":"0x1456e8c80","site":"0x1456f4fe5"}`)。
// 入口 `test dl,dl / je` 先看"有没有正文",随后按下面**固定顺序**读六段,每段都是
// "先一个 u32 段计数器,再按计数读条目":
//
//	段①  u32 n; n × { u32 物品号, u32 格位值, u32 总数 }
//	      → 对 `0x14543DB90(物品号)` 查到的容器逐下标 `0x14752BD40(容器,下标)`,
//	        只有分类结果 **== 0** 的下标才 `0x14531B4A0(物品号, 下标, 格位值)`;
//	        每条另外无条件 `0x1453245D0(物品号, 总数, 0)`。
//	段②  u32 n; n × { u32 物品号, u32 总数 } → 无条件 `0x14531B680(物品号, 总数)`。
//	段③  u32 n; n × { u32 物品号, u32 格位值, u32 总数 } → 分类 **== 1** 时写格位值,
//	        再 `0x1453245D0(物品号, 总数, 1)`。
//	段④  u32 n; n × { u32 物品号, u32 总数 }
//	段⑤  u32 n; n × { u32 物品号, u32 格位值, u32 总数 } → 分类 **== 3** 时写格位值,
//	        再 `0x1453245D0(物品号, 总数, 3)`。
//	段⑥  u32 n; n × { u32 物品号, u32 总数 }
//	读完六段后 `0x1456E8F24 call 0x14531B790`(= 提交),再刷新两处界面
//	(`0x146A10BB0(...,0x854)` 与 `(...,0xFEF)`)。
//
// 三点必须记住:
//
//  1. **六个段计数器是无条件读的**,所以最小合法正文是 6×u32 = 24 字节。
//     少读一个 u32 就会让读包器下溢(本机读包器下溢的表现见
//     gamewire.CeraPurchaseAck 的注释)。空列表用 0 表示,不是省略。
//     整个正文 25 字节 = 1 个分发标志 + 24。
//  2. 段的"分类"是**客户端**按物品定义算出来的(`0x14752BD40`),
//     我们只负责把同一物品号放进它该去的那一段;放进别的段会被静默丢弃。
//  3. 同一形状也被 **NOTI1569**(`ENUM_CMDPACKET_FIND_7GOLD_BULLION`,
//     处理器 `0x145767850`)使用,所以这段结构是"物品号 + 计数"的通用容器,
//     不是 707 独有。
//
// 本机服务端**不记录商店购买额度**(PVF 里也没有把它投影进任何目录),
// 所以调用方传 nil,发出去的是六段全 0 的 24 字节 —— 语义是"没有任何一条
// 购买计数记录",这是当前唯一有依据的内容,不编造额度。
//
// 首字节 `1` 是**类 1 分发器消费的成功标志**(与 CeraPurchaseAck/ItemMoveAck
// 同一条约定):处理器的入口是 `test dl,dl / je`,DL 就是分发器从正文第一字节
// 取出来传进去的;所以正文必须比处理器读的字段多一个前导字节。
type ShopPurchaseRecord struct {
	ItemID    uint32
	SlotValue uint32
	Count     uint32
}

// ShopPurchasePlainRecord 是段②/④/⑥ 里那种"只有物品号 + 总数"的条目。
type ShopPurchasePlainRecord struct {
	ItemID uint32
	Count  uint32
}

// ShopPurchaseGroup 是一段"分类"下的两组条目。Kind 是客户端分类号(0/1/3),
// 越界的 Kind 会被忽略(客户端没有第四段可写)。
type ShopPurchaseGroup struct {
	Kind    uint32
	Slotted []ShopPurchaseRecord
	Plain   []ShopPurchasePlainRecord
}

// shopPurchaseKinds 是客户端读包顺序对应的三个分类号,顺序不能改。
var shopPurchaseKinds = [3]uint32{0, 1, 3}

// ShopPurchaseCounts 按客户端读包顺序拼出 CMD707 应答体(含分发成功标志)。
func ShopPurchaseCounts(groups []ShopPurchaseGroup) []byte {
	byKind := make(map[uint32]ShopPurchaseGroup, len(groups))
	for _, g := range groups {
		byKind[g.Kind] = g
	}
	b := []byte{1}
	for _, kind := range shopPurchaseKinds {
		g := byKind[kind]
		b = binary.LittleEndian.AppendUint32(b, uint32(len(g.Slotted)))
		for _, r := range g.Slotted {
			b = binary.LittleEndian.AppendUint32(b, r.ItemID)
			b = binary.LittleEndian.AppendUint32(b, r.SlotValue)
			b = binary.LittleEndian.AppendUint32(b, r.Count)
		}
		b = binary.LittleEndian.AppendUint32(b, uint32(len(g.Plain)))
		for _, r := range g.Plain {
			b = binary.LittleEndian.AppendUint32(b, r.ItemID)
			b = binary.LittleEndian.AppendUint32(b, r.Count)
		}
	}
	return b
}
