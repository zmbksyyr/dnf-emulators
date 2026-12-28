// [115US-NEW:server-broadcast] 二开新增（上游基线无此文件）
package protocol

import "encoding/binary"

// NOTI 86 ENUM_NOTIPACKET_SERVER_BROADCAST 的广播类型。
//
// 客户端处理器 sub_1452E31D0 的跳转表共 31 个分支；type 1 是装备强化/增幅/
// 改造结果公告（2026-10-21 IDA 反编译 + 注册点 0x1452F9714 实证：
// `lea r8, sub_1452E31D0` / `lea edx, [r9+56h]` → NOTI 86）。
const (
	ServerBroadcastTypeEnhancement byte = 1
)

// 强化公告里的强化方式字节（客户端 case 1 的 [rsp+50] 选择 dstr）。
const (
	EnhancementBroadcastReinforce byte = 0 // dstr 1673 / 1674
	EnhancementBroadcastAmplify   byte = 1 // dstr 69087 / 69088
	EnhancementBroadcastModify    byte = 6 // dstr 69089 / 69090
)

// ServerBroadcastEnhancement 构造 NOTI86 type 1 体：装备强化/增幅结果公告。
//
// 字段顺序严格按客户端 sub_1452E31D0 的读取序（每步都是 146EA09F0/1920/0BA0
// 从包体游标读一个定宽值）：
//
//	u8  type      = 1
//	u8  success   0 = 失败，非 0 = 成功
//	u16 actor     公告者 wire id（客户端 145F0BFA0 在频道用户表里取角色名）
//	u32 template  装备模板 id（客户端 14500A970 取物品名）
//	u8  level     等级；失败分支客户端会按物品类别 +1 显示尝试等级
//	u8  mode      0 = 强化，1 = 增幅，6 = 改造
//	u32 instance  客户端物品对象实例号（本服没有单件实例号，用 0）
//
// 文案在客户端本地化：成功 1673/69087/69089，失败 1674/69088/69090。
func ServerBroadcastEnhancement(success bool, actor uint16, template uint32, level, mode byte, instance uint32) []byte {
	p := []byte{ServerBroadcastTypeEnhancement, 0}
	if success {
		p[1] = 1
	}
	p = binary.LittleEndian.AppendUint16(p, actor)
	p = binary.LittleEndian.AppendUint32(p, template)
	p = append(p, level, mode)
	p = binary.LittleEndian.AppendUint32(p, instance)
	return p
}
