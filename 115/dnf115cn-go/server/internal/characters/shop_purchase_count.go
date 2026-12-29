package characters

import (
	"encoding/binary"
	"fmt"
)

// ShopPurchaseCountQuery 是 CMD707(ENUM_CMDPACKET_SHOP_PURCHASE_COUNT)的请求正文。
//
// 取证(2026-09-17,静态 + 全量抓包,当前 CN 55.9.19.0):
//
//   - 发送器 `0x145324350`:整段只有 `0x1471122B0(pkt,0x2C3)` + `0x147113740(pkt,ecx)`,
//     也就是**正文只有一个 u32**,值来自调用方的 `ecx`(物品模板号)。
//   - 本机全量抓包(`runtime/**/game-*-request-*-id-707.bin.decrypted`)共 330 份、
//     长度全为 8(= u32 + 密文补齐到 8 的倍数),出现过的值:
//     `400001265`(307 次)、`2`、`1`、`400000247`、`400000241`、`100001593`、`100001774`
//     —— 全在物品模板号区间里,没有出现过负数或指针样值。
//   - 调用点(8 处,例 `0x1419E86CB`、`0x14533C12B`、`0x1456A6168`)都发生在
//     "面板/商城打开"那一段请求序列里:同一串里还有 CMD63(CERA 余额)、
//     CMD433、CMD67、CMD120、CMD862(见 runtime/channel-20260912-204116)。
//
// 客户端对 CMD707 **有**接收处理器 `0x1456E8C80`,所以这条必须应答;
// 应答形状见 gamewire.ShopPurchaseCounts 的取证注释。
type ShopPurchaseCountQuery struct {
	ItemID uint32
}

// DecodeShopPurchaseCountQuery 只接受实测过的 8 字节排布:u32 商品号 + 7 字节零补齐。
func DecodeShopPurchaseCountQuery(b []byte) (ShopPurchaseCountQuery, error) {
	var q ShopPurchaseCountQuery
	if len(b) != 8 {
		return q, fmt.Errorf("unsupported shop purchase count envelope of %d bytes", len(b))
	}
	for _, v := range b[4:] {
		if v != 0 {
			return q, fmt.Errorf("unknown shop purchase count padding")
		}
	}
	q.ItemID = binary.LittleEndian.Uint32(b)
	return q, nil
}
