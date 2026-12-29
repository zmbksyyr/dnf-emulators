package gamewire

import "encoding/binary"

// CeraBalance 是 NOTI53:点券/代币券/欢乐代币券余额下发(商城与货币目录显示的就是它)。
//
// 取证分两步:
//  1. 参考实现(只参考思路,不搬代码):90CN 服务端 `cera_shop_purchase.go` 里
//     `currentCeraShopUpdateMsgID = 0x0035`,推送体由 `cera_shop_protocol.go` 的
//     `buildCurrentCeraShopBalanceBody(cera)` 拼出 = `u8 1 + i32 点券 + u32 代币券 +
//     u32 欢乐代币券`(13 字节);两个 token 字段在 90CN 里因为没有仓库而恒为 0。
//  2. 在本机客户端上核对(这一步不能省,参考版本的细节不一定对):注册表
//     `registrations-all.json` 里 id 53 的通知处理器是 `0x145755740`,它的读取序是
//     **u8, u32, u32, u32**(`sieve_handlers_v79.py 50 56`)—— 与上面 13 字节的排布逐字段吻合,
//     所以按这个形状发给本客户端是安全的。
//
// 三个值都由调用方给(本地没有支付渠道,数值来自 server/configs/local-wallet.json,
// 不写进代码)。
func CeraBalance(cera, token, happyToken uint32) []byte {
	b := []byte{1}
	b = binary.LittleEndian.AppendUint32(b, cera)
	b = binary.LittleEndian.AppendUint32(b, token)
	b = binary.LittleEndian.AppendUint32(b, happyToken)
	return b
}
