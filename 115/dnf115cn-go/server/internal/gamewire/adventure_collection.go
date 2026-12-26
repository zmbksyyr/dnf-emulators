package gamewire

import (
	"encoding/binary"
	"fmt"
)

// AdventureCollectionNotify 是 NOTI1331(mode 1,装备图鉴)的权威登记状态。
//
// 布局取证(本机隔离客户端 DNF.exe 55.9.19.0,全部静态):
//   - 入口 0x1440CE460 先读头 4 个字段:u32 mode(0=怪物卡片,1=装备图鉴,
//     2=冒险团名单)、u8、u32、u16,随后把 (mode==0, u16, u8, u32, 0) 传给
//     共享解析器 0x1440CECA0;mode 1/2 各走各的分支。
//   - 0x1440CECA0 接着读正文:u32 日期(YYYYMMDD,0x1440cf201 起按
//     /10000、/100%100、%100 拆年月日)+ 4×u8 + 0x1471162D0 的长度前缀大结构
//     (0x2418 字节,memcpy 进栈上定长缓冲,长度必须 ≤ 0x2418)+ 0x1471163F0
//     宽字符串(容量 0x11)+ u16 条目数 + 每条 u8 种类 + 0x84 字节长度前缀记录
//   - u32 + u16 + u8 + 宽字符串(容量 0x1E)+ u32 组数 + 每组 u32,u32。
//   - 大结构偏移 0x70 起 0x400 组 (u32, u32) 在 0x1440cf5d6 逐组读入:
//     第一字段非零才插入管理器(单例 *0x14EFDA808)+0x1e0+0xa0 的 map
//     (节点键在 +0x1c,值在 +0x20),所以键是**第一字段**、值第二字段,
//     且第一字段不能为 0。
//   - 装备图鉴格位重画 0x141B562A0 → 0x141B53BE0 对每个 [need item index]
//     模板调 0x1440C8C00(manager, type, 模板号)查 manager+(type+0x85)*16
//     的 map(键同样在节点 +0x1c),查到的槽位用正常贴图,查不到用暗色贴图。
//     因此"已登记"按**物品模板号**匹配,登记表里存什么就发什么。
//   - 管理器只由 NOTI1331 喂数据;CMD2139 应答成功后客户端不会重新请包,
//     所以这条通知必须在登记后(以及登录/开图鉴时)主动补发。
//
// 头字段的 u8/u32/u16 必须与客户端会话全局一致,否则 0x1440cf23f 起的校验
// 失败、整条通知被静默忽略。u8/u32 只由 CHANNELINFO 通知(0x14571db00,
// 服务端未发送)设置,当前会话保持初值 0;u16 是客户端当前会话号——实测
// 0x14E58D4F8 等于所选角色号,与 CMD1395 应答头 u16 回显的角色号一致,
// 所以这里传角色号。2026-09-16 实测:u16 传 0 时校验失败、管理器所有 map
// 都为空、格位不亮;改传角色号后校验通过。
func AdventureCollectionNotify(templates []uint32, sessionU16 uint16, dateYYYYMMDD uint32) ([]byte, error) {
	if len(templates) > 0x400 {
		return nil, fmt.Errorf("too many registered collection templates: %d", len(templates))
	}
	const blobSize = 0x2418
	blob := make([]byte, blobSize)
	for i, template := range templates {
		if template == 0 {
			return nil, fmt.Errorf("registered collection template must be non-zero")
		}
		// 偏移 0x70 起 0x400 组 (键=模板号, 值=状态);状态 1 = 已登记。
		binary.LittleEndian.PutUint32(blob[0x70+i*8:], template)
		binary.LittleEndian.PutUint32(blob[0x74+i*8:], 1)
	}
	body := make([]byte, 0, 64+len(blob))
	body = binary.LittleEndian.AppendUint32(body, 1)          // mode 1 = 装备图鉴
	body = append(body, 0)                                    // u8  会话回显字段,当前会话为 0
	body = binary.LittleEndian.AppendUint32(body, 0)          // u32 会话回显字段,当前会话为 0
	body = binary.LittleEndian.AppendUint16(body, sessionU16) // u16 会话号 = 角色号
	body = binary.LittleEndian.AppendUint32(body, dateYYYYMMDD)
	body = append(body, 0, 0, 0, 0) // 4×u8
	body = binary.LittleEndian.AppendUint32(body, uint32(len(blob)))
	body = append(body, blob...)
	// 两个宽字符串由 0x1471163F0 读取:u32 长度 + 原始字节(容量 0x11 / 0x1E,
	// 第三参数 r8=0 时长度 0 等价于空串)。注意长度前缀是 4 字节,不是 u16。
	body = binary.LittleEndian.AppendUint32(body, 0) // wstr(0x11) 长度 0
	body = binary.LittleEndian.AppendUint16(body, 0) // u16 条目数 0
	body = binary.LittleEndian.AppendUint32(body, 0) // u32
	body = binary.LittleEndian.AppendUint16(body, 0) // u16
	body = append(body, 0)                           // u8
	body = binary.LittleEndian.AppendUint32(body, 0) // wstr(0x1e) 长度 0
	body = binary.LittleEndian.AppendUint32(body, 0) // u32 组数 0
	return body, nil
}

// AdventureCollectionQueryNotify 是 NOTI2425(0x979,装备图鉴登记模板表)。
//
// 取证:冒险图鉴模块注册函数 0x1440C9D20 用 `lea r8,[rip+0x4273]` 把
// 0x1440CE0C0 绑到 NOTI 0x979(=2425)。0x1440CE0C0 依次读:
//
//	u32 type          (0=怪物卡片,1=装备图鉴)
//	u32 count1
//	count1 × u32      —— 逐条插进管理器 (type+0x85)*16 的 map(0x850/0x860)
//	u32 count2
//	count2 × u32      —— 逐条插进管理器 (type+0x87)*16 的 map(0x870/0x880)
//
// 图鉴格位重画 0x141B53BE0 对每个 [need item index] 模板调 0x1440C8C00 查
// (type+0x85)*16 的 map,查到的槽位用正常贴图、查不到用暗色贴图——所以
// "已登记、点亮"只取决于第一组(count1)里有没有该模板号。NOTI1331 只负责日期/
// 字符串/概要位图等头部,不直接点亮格位。
//
// 第二组(count2)是"已登记组号"表,由 0x1440C8BB0 用组号查询,决定图鉴窗口的
// 组状态与任务"登记装备"条件是否满足;组号必须从当前 PVF 的
// adventurecollection.cos 按"模板→组"换算,不能按模板号冒充。
func AdventureCollectionQueryNotify(mode uint32, templates, groups []uint32) ([]byte, error) {
	body := binary.LittleEndian.AppendUint32(nil, mode)
	body = binary.LittleEndian.AppendUint32(body, uint32(len(templates)))
	for _, template := range templates {
		body = binary.LittleEndian.AppendUint32(body, template)
	}
	body = binary.LittleEndian.AppendUint32(body, uint32(len(groups)))
	for _, group := range groups {
		body = binary.LittleEndian.AppendUint32(body, group)
	}
	return body, nil
}
