// [115US-NEW:venus] 二开新增（上游基线无此文件）
package main

import (
	"dfolan/internal/catalog"
	"dfolan/internal/dungeon"
	"dfolan/internal/game/protocol"
	"dfolan/internal/legion"
	"testing"
)

// 10.20 玩家反馈：美神维纳斯打完 boss 不结算、卡在地图里只能撤退、无奖励。
// 根因是终点清怪投影用 LivingMonsters() 判活 —— 它把 team0 剧情 actor 与
// NonCombat 演出假身也算活怪，而这些对象永远不会上报死亡（boss 死亡时客户端
// 只连带清掉 team≠0 的普通怪，见 session.go ConfirmDeath 的 FFFF 无主口径），
// 于是投影门禁永不放行、MarkCompleted 永远走不到。修复后与伊斯 ArenaBoss
// 结算（roomEnemiesDead）同口径。本测试锁住两个方向：
//  1. 房里只剩演出 actor/假身时，终点关照样 MarkCompleted；
//  2. 真敌人（team≠0）活着时门禁仍然不放行。
func TestVenusStageProjectionIgnoresCinematicActors(t *testing.T) {
	build := func() *worldSession {
		boss := protocol.DungeonMonster{Entity: 0x101, Template: 109016985, Rank: 3, Team: 100}
		cinematic := protocol.DungeonMonster{Entity: 0x102, Template: 109016990, Team: 0}
		displayDummy := protocol.DungeonMonster{Entity: 0x103, Template: 109016991, Team: 100, NonCombat: true}
		s := &dungeon.Session{
			Definition: catalog.DungeonDefinition{ID: legion.VenusStageDungeons[2]},
			Loaded:     true,
			Monsters:   []protocol.DungeonMonster{boss, cinematic, displayDummy},
			Dead:       map[uint16]bool{0x101: true},
		}
		return &worldSession{
			venus:         &venusRun{choice: 0, stage: 2, entered: true},
			activeDungeon: s,
		}
	}
	// 终点关（普通模式 endpoint=2）：boss 已死、房里只剩永不上报的演出对象 ——
	// 投影必须放行并 MarkCompleted，否则结算链（completeVenusStage）永不触发。
	w := build()
	seen := false
	w.venusStageProjection(func(e map[string]any) {
		if e["kind"] == "venus_stage_cleared" && e["endpoint"] == true {
			seen = true
		}
	})
	if !w.activeDungeon.Completed() || !seen {
		t.Fatal("endpoint projection blocked by unreportable cinematic actors",
			w.activeDungeon.Completed(), seen)
	}
	// 反向：真敌人未死时门禁不放行（进度不被提前推进）。
	w2 := build()
	w2.activeDungeon.Dead = map[uint16]bool{} // 无人上报死亡：boss 仍活着
	w2.venusStageProjection(func(map[string]any) {})
	if w2.activeDungeon.Completed() {
		t.Fatal("projection admitted while a real enemy is alive")
	}
	if w2.venus.cleared[2] {
		t.Fatal("cleared flag advanced while a real enemy is alive")
	}
}
