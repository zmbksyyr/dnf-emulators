package characters

import "fmt"

// SyncItemSpace 是 CMD862(ENUM_CMDPACKET_SYNC_ITEM_SPACE)的请求正文。
//
// 取证(2026-09-17,静态 + 全量抓包,当前 CN 55.9.19.0):
//
//   - 发送器 `0x145E65030`:入口 `movzx ebx,cl` 只拿一个 u8,正文只写一个 u8
//     (`0x145E657A movzx edx,bl / call 0x147113720`),没有别的字段。
//     `0x145E65045 add edx,0x3E8` 说明它对自己做了 **1000 毫秒限流**:
//     同一个空间 1 秒内不会问第二次。
//   - 调用点都在 CMD19(ENUM_CMDPACKET_MOVE_ITEMSPACE)处理器 `0x1456D2500` 里:
//     `0x1456D396A mov cl,0xFF / call 0x145E65030`、`0x1456D5223` 同形
//     —— 也就是**移动物品之后**要求服务端重发该空间的权威内容。
//   - 本机全量抓包:`runtime/**/game-*-request-*-id-862.bin.decrypted`
//     共 23 份,长度全为 8(= u8 + 密文补齐到 8 的倍数),首字节全为 `0xFF`。
//
// 所以 `0xFF` 是"不指定具体空间/全部"的哨兵值,不是空间号(空间号只有
// 0 主背包、1 装扮、2 金库、3 已穿戴)。
//
// **更正(2026-09-17 晚,handler_probe.py 全量筛查)**:早前记的"客户端对 862 没有
// 接收处理器"是**错的**。本机注册表里 862 的 COMMAND 处理器是 `0x1456A7560`,
// 函数体内嵌 `CMDFUNC_ENUM_CMDPACKET_SYNC_ITEM_SPACE` 与
// `LOG>> Equipment Synchronization Success`(源文件 `GameCoreNetwork_CMD_Etc.cpp`),
// 入口 `test dl,dl; je 0x1456A764D`:dl=1 时**只打日志并让管理器按 id=0x13(CMD19)
// 重发**。也就是说回一个同号 862 不会同步任何列表,反而会让客户端再发一次 CMD19,
// 与它自身的 1000 毫秒限流形成自激。**结论不变**:服务端不抢这个回调,
// 改推送既有通知通道上的权威列表(NOTI13 主背包 / NOTI14 空间 3 已穿戴)。
type SyncItemSpace struct {
	// Space 是客户端点名的空间号,`SyncItemSpaceAll`(=0xFF)表示不限。
	Space byte
}

// SyncItemSpaceAll 是 CMD862 正文里"不限空间"的哨兵值(本机 23/23 份抓包都是它)。
const SyncItemSpaceAll byte = 0xff

// DecodeSyncItemSpace 只接受实测过的排布:密文补齐后恒为 8 字节,首字节是空间号,
// 其余 7 个字节必须是零填充。多认字节就会把填充当成第二段数据(历史教训见
// CreateRequest 的补齐校验)。
func DecodeSyncItemSpace(b []byte) (SyncItemSpace, error) {
	var s SyncItemSpace
	if len(b) != 8 {
		return s, fmt.Errorf("unsupported item space sync envelope of %d bytes", len(b))
	}
	for _, v := range b[1:] {
		if v != 0 {
			return s, fmt.Errorf("unknown item space sync padding")
		}
	}
	s.Space = b[0]
	return s, nil
}
