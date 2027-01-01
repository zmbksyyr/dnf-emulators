package dnfbridge

import "longheng.io/server/internal/modules/dnf/worldmap"

// 本文件是「深渊史诗装备件数池：每把（每次通关）最多结算一次」的运行态闸门。
//
// ── 为什么需要它 ────────────────────────────────────────────────────────────
//
// `gm-config.json` 的 `abyssDrop.epicPoolEnabled` 按用户口径是**每把**：
//
//	普通深渊：20% 概率出史诗；出了以后 1/2/3/4 件 = 50/30/15/10（权重归一化）。
//
// 但件数池的消费点 `currentNativePVFHellReward`（private_pvf_drop_rules.go）是
// **每结算点**被调用的：
//
//   - 普通深渊每个「深渊房间」最后一波清空时结算一次；
//   - 组队时每名成员各结算一次（各自独立掉落）；
//   - 历史事件记录过同一个深渊房间有**两个波次组**各触发一次奖励结算
//     （见 dungeon_hell_party_reward_epic_window.go 头部的线上实测）。
//
// 同一把里只要结算点 > 1，件数池就会滚多次、史诗件数按倍数累计 —— 这正是操作者
// 看到的「设了 40% 出 1–4 件，实际却每次好几件/必出多件」的形状。
//
// ── 口径 ────────────────────────────────────────────────────────────────────
//
// 本闸门按「一次进图 × 一个角色」只放行**一次**件数池：
//
//	第 1 个结算点 → 允许滚（rollEpicPool 照旧消费随机数）；
//	同把后续结算点 → 不允许滚（不消费任何随机数，事件里 `abyss_drop_epic_pool_skipped=true`）。
//
// 随机数口径：被否决的结算点**一个随机数都不多抽**，所以 8 投 / 保底碎片 / 普通怪掉落
// 的 LCG 轨迹逐位不变；只有"这一把还滚不滚件数池"这一个布尔判定变了。
//
// 开关面：本闸门只在 `epicPoolEnabled` 生效时参与（由调用方 `hot.epicPoolActive()` 先判）；
// `epicPoolEnabled=false` ⇒ 整条路径不执行，行为逐字节等于改动前。

// claimAbyssEpicPool 返回「这一把的件数池还能不能为该角色滚一次」。
//
// 返回 true = 本次结算可以滚（并已记账）；false = 本把已经滚过。
// runtime 为空（离线用例/未进图）⇒ 恒 true（不改变旧语义）。
func (runtime *runtimeDungeonState) claimAbyssEpicPool(characterID uint16) bool {
	if runtime == nil {
		return true
	}
	if runtime.abyssEpicPoolRolled == nil {
		runtime.abyssEpicPoolRolled = make(map[uint16]bool, 2)
	}
	if runtime.abyssEpicPoolRolled[characterID] {
		return false
	}
	runtime.abyssEpicPoolRolled[characterID] = true
	return true
}

// abyssEpicPoolClaimed 报告该角色本把是否已经滚过件数池（只读，诊断用）。
func (runtime *runtimeDungeonState) abyssEpicPoolClaimed(characterID uint16) bool {
	if runtime == nil {
		return false
	}
	return runtime.abyssEpicPoolRolled[characterID]
}

// claimEpicRoadSettlement 返回「这一把的史诗之路 boss 池结算还能不能为该角色执行」。
func (runtime *runtimeDungeonState) claimEpicRoadSettlement(characterID uint16) bool {
	if runtime == nil {
		return true
	}
	if runtime.epicRoadSettled == nil {
		runtime.epicRoadSettled = make(map[uint16]bool, 2)
	}
	if runtime.epicRoadSettled[characterID] {
		return false
	}
	runtime.epicRoadSettled[characterID] = true
	return true
}

// currentDungeonRoomIsBossRoom 报告当前房间是否是本次 maze 的 boss 房：
// Boss 坐标 → scene.Boss → 迷宫最后一列（Width-1）→ 兜底 true。
func currentDungeonRoomIsBossRoom(runtime *runtimeDungeonState, scene worldmap.DungeonRoomScene) bool {
	if runtime == nil || runtime.MazeIndex < 0 || runtime.MazeIndex >= len(runtime.Dungeon.Mazes) {
		return false
	}
	maze := runtime.Dungeon.Mazes[runtime.MazeIndex]
	if maze.Boss != nil {
		return maze.Boss.X == scene.Coordinate.X && maze.Boss.Y == scene.Coordinate.Y
	}
	if scene.Boss {
		return true
	}
	if maze.Width.Set && maze.Width.Value > 0 {
		return scene.Coordinate.X == maze.Width.Value-1
	}
	return true
}
