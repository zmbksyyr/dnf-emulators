package protocol

import "encoding/binary"

// 里程（Mileage）：DNF 的账号级点券消费返还积分。客户端 op 名与 id：
//
//	NOTI 413  (0x019D) ENUM_NOTIPACKET_MILEAGE_DATA              登录/进场下发里程状态
//	NOTI 524  (0x020C) ENUM_NOTIPACKET_UPDATE_MILEAGE_DATA       里程变动通知（获得）
//	NOTI 2163 (0x0873) ENUM_NOTIPACKET_CHARACTER_FATIGUE_MILEAGE 疲劳里程（固定向量）
//
// reader 宽度用客户端镜像 DFO.exe 逐条复测（capstone）：
//
//	413 handler 0x1452DA540 依次读 u8(0x146EA09F0) + u32(0x146EA0BA0) + u32
//	524 handler 0x1452EC630 依次读 u8 + u32 + u32 + u32，并以
//	   "Earned %d Mileage Point(s). (%d in total)"（dstr 0x8A03）显示 (B-A, B)，
//	   A=变动前余额、B=变动后余额；type 落在 {0x0A} 或 {7,8,9} 时换其它文案。
//	登记点 0x1452F9F7C/0x1452F9F93 把 0x19D→0x1452DA540、0x20C→0x1452EC630 钉死；
//	0xC6（NOTI 198 MILEAGE）指向 0x14014DE90，实测是填充字节（ret 0 + int3），
//	客户端里没有实际处理器，不要用它下发里程。
//
// 本地只发客户端真正会读的最小长度（413=9B、524=13B）。官服/抓包里的帧更长
// （32/40B），多出来的尾部字节客户端 reader 不消费；写长了反而会踩
// preparePackets 的帧长约束，故按 reader 宽度收口。
//
// 字段语义（2026-10-06 实时抓包 081202 与 20261006-050810 对照钉死）：
//
//	413 = u8 type(0x01) + u32 里程余额 + u32 里程累计(gauge) [+ 尾部 tick]
//	524 = u8 type     + u32 变动前余额 + u32 变动后余额 + u32 累计(gauge) [+ 尾部 tick]
//
// gauge 是「历史累计获得」的单调不减计数，余额 = gauge − 已消费：
// 消费只扣余额（413 的第 1 个字段 / 524 的 new），gauge 不动。

// MileageData 封 NOTI 413 包体（9 字节）：u8 type=0x01, u32 里程余额, u32 里程累计。
//
// 抓包 081202 ln=9272 明文 010b000000 11000000… → 余额=11、累计=17；
// 050810 ln=5352 明文 010500000005000000… → 余额=累计=5（未消费）。
func MileageData(points, gauge uint32) []byte {
	p := make([]byte, 9)
	p[0] = 0x01
	binary.LittleEndian.PutUint32(p[1:], points)
	binary.LittleEndian.PutUint32(p[5:], gauge)
	return p
}

// UpdateMileageData 封 NOTI 524 包体（13 字节）：
//
//	u8 type=0x02, u32 变动前余额, u32 变动后余额, u32 里程累计
//
// 前四个字段由 handler 的 reader 顺序直接钉死（u8,u32,u32,u32），客户端按
// (后余额-前余额, 后余额) 显示 "Earned N Mileage Point(s). (M in total)"。
// 第 4 个字段是累计 gauge（不等于余额；仅在未消费时为同一个数）。
func UpdateMileageData(prev, total, gauge uint32) []byte {
	p := make([]byte, 13)
	p[0] = 0x02
	binary.LittleEndian.PutUint32(p[1:], prev)
	binary.LittleEndian.PutUint32(p[5:], total)
	binary.LittleEndian.PutUint32(p[9:], gauge)
	return p
}

// CharacterFatigueMileage 封 NOTI 2163 包体。官服全库 118 帧逐字节相同，
// 是固定向量（与 NOTI1719 SEC_PING_CHECK 同形），本地照抄。
func CharacterFatigueMileage() []byte {
	return []byte{
		0x00, 0x00, 0x00, 0x00, 0xE1, 0x6B, 0xA3, 0x76, 0x3F,
		0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
	}
}
