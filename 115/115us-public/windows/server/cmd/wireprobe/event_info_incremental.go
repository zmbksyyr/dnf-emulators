// [115US-NEW:activity-noti108] 二开新增（上游基线无此文件）
package main

// 增量活动开放（NOTI108 EVENT_INFO count==1 帧）—— 自天青整合同源实现移植（2026-10-18）。
//
// ## 为什么需要它
//
// 客户端对 NOTI108 按 count 分流（抓包文档《活动开放机制与手动开启》§2，客户端
// `0x145696A90`）：
//
//	count == 1  → **增量**：只把这一个 id 加进开放 bitmap，其余不动
//	其它        → **全量**：遍历 id 1..11000，加列表里的、删不在列表里的
//
// 进城那条 townEventInfoTable 是「19 条频道门 + 活动行 + Boost 行」的全量表 ⇒ 客户端把
// **不在表里的所有开放时段全部清掉** ⇒ 签到、通行证、世界BOSS 等入口在客户端全部视为
// 「活动关闭」。修法：全量帧之后逐条补 count==1 的增量帧 —— 全量帧负责「清到已知基线」，
// 增量帧负责「把要开的 id 一个个加回去」，两者不冲突（增量只加不删）。
//
// 体布局：u16 count(=1) + u16 id + u8 hasExtra(=0，不载荷) + 0x00 尾。
// hasExtra=0 是合法形态（官方 77 条里就有无名记录），客户端只读 id ⇒ 不会因缺载荷而崩。
//
// ## 开关
//
// DFO_EVENT_INFO_INCREMENTAL=off/0/false ⇒ 不补发增量帧（回到纯全量表行为）；
// 其余（含未设）= 默认开启。值也可由 configs/activity-settings.json 提供
// （见 activity_settings.go），重启网关生效。
import (
	"os"
	"strings"
)

// eventInfoOpenScheduleIDs 是官服抓包（同一套 115 客户端）EVENT_INFO 全表的
// 77 个开放时段 ID，逐字取自天青整合同源实现。这些 id 同时门控【活动入口】与
// 【频道显示】：缺的里面包含频道门与系统/UI 开关（4158 EventChannelBuff、
// 316 Party Play Optimization、9003 Dungeon Loading Speed、805 Reinforcement Rate
// Show、4196 DFO Web Guide、4012 SecurityDailyReward、9000 CHARACTER RECOMMEND
// MARK、2578/2579 任务系统…）。
//
// 已知代表：331 每日签到 / 662 直升成长 / 665 毕业挑战 / 685 神谕模块研究 /
// 1093 追加掉落 / 776 伊斯军团 / 462 希洛克 / 482 奥兹玛 / 640/641 巴卡尔 /
// 590/626 阿斯兰 / 899 德莱济 / 977 人造神 / 812 伊奈黄昏战争 / 814 世界BOSS /
// 412 Neo 高级免费团本 / 628 半团本竞拍 / 642 黄昏岛 / 2449 恶魔战争。
// 增量模式只加不删，与全量表内已有的 id 重复补发无害。
var eventInfoOpenScheduleIDs = []uint16{
	4, 5, 15, 22, 58, 115, 129, 131, 157, 265,
	266, 278, 295, 316, 331, 333, 389, 412, 414, 417,
	426, 433, 456, 462, 473, 482, 516, 521, 590, 621,
	625, 626, 627, 628, 640, 641, 642, 662, 665, 670,
	675, 680, 681, 682, 685, 755, 776, 778, 805, 812,
	814, 885, 899, 975, 977, 1007, 1037, 1093, 2370, 2449,
	2578, 2579, 2595, 4012, 4158, 4168, 4196, 4202, 4211, 4215,
	9000, 9003, 10000, 10005, 10007, 10017, 10018,
}

// eventInfoIncremental 生成一条 count==1 的 NOTI108 体（见文件头注释）。
func eventInfoIncremental(id uint16) []byte {
	return []byte{
		1, 0, // count = 1 ⇒ 增量模式
		byte(id), byte(id >> 8), // 开放时段 ID
		0, // hasExtra = 0：不带名字/窗口载荷
		0, // 与全量表一致的 0x00 尾
	}
}

// eventInfoIncrementalOn 读开关（调用时读环境，便于 activity-settings 注入与测试覆盖）。
func eventInfoIncrementalOn() bool {
	switch strings.ToLower(strings.TrimSpace(os.Getenv("DFO_EVENT_INFO_INCREMENTAL"))) {
	case "off", "0", "false":
		return false
	}
	return true
}

// eventInfoIncrementalBodies 按 openScheduleIDs 逐条生成增量帧体。
func eventInfoIncrementalBodies() [][]byte {
	if !eventInfoIncrementalOn() {
		return nil
	}
	out := make([][]byte, 0, len(eventInfoOpenScheduleIDs))
	for _, id := range eventInfoOpenScheduleIDs {
		out = append(out, eventInfoIncremental(id))
	}
	return out
}
