package dnfbridge

import (
	"strconv"
	"time"

	"longheng.io/server/internal/modules/dnf/raid"
)

// 二阶段开局必须立刻求值一次进度程序。
//
// 现场（2026-11-29 卢克，线上 abyssfix/autopick 版本）：
//
//	etc/raid/luke/luke.etc 里二阶段所有副本的 [INIT STATE] 都是 hide（状态 2），
//	只有程序执行到这段才会打开入口：
//
//	    [TRIGGER] [IF] [2PHASE INIT] 0 [/TRIGGER]
//	    [BEHAVIOR]
//	      [SET] [2PHASE INIT] 1
//	      [SET TIMER] 1 5054 10
//	      [SET DUNGEON STATE] 5311 open
//	      [SET DUNGEON STATE] 5313 open
//	    [/BEHAVIOR]
//
//	而 raid_clock 在 b.PhaseCompleted 为真时只尝试推进、不再 tick 进度程序；
//	一旦推进成功却没有立刻求值，二阶段就没有任何 State==0 的副本，
//	玩家看到地图却点不进去（currentRaidDungeonSelectionAllowed 最后一步 return false）。
//
// 本文件在推进成功后立刻 Tick 一次，让上面的初始化触发立即生效；
// 若 tick 完仍然没有可选副本，把每个副本的状态码打进日志，不再静默。
func (s *Service) tickCurrentRaidNextPhaseLocked(b *runtimeRaidBattle, next *raid.AntonProgression, at time.Time) (*raid.AntonProgression, bool, error) {
	if b == nil || next == nil {
		return next, false, nil
	}
	ticked, err := next.Tick(at)
	if err != nil {
		s.logInfo("dnfbridge raid next phase tick failed",
			"instance_id", b.InstanceID, "mode", b.Mode, "phase", b.Phase, "error", err)
		return next, currentRaidHasOpenDungeon(b.Dungeons), err
	}
	b.Anton = ticked
	b.Dungeons = ticked.Dungeons()
	open := currentRaidHasOpenDungeon(b.Dungeons)
	if !open {
		s.logInfo("dnfbridge raid next phase dungeons hidden",
			"instance_id", b.InstanceID,
			"mode", b.Mode,
			"phase", b.Phase,
			"dungeons", currentRaidDungeonStateDigest(b.Dungeons),
			"effect", "no_selectable_dungeon_after_phase_start")
	}
	return ticked, open, nil
}

func currentRaidHasOpenDungeon(list []raid.DungeonState) bool {
	for _, dungeon := range list {
		if dungeon.State == 0 {
			return true
		}
	}
	return false
}

func currentRaidDungeonStateDigest(list []raid.DungeonState) string {
	out := ""
	for i, dungeon := range list {
		if i != 0 {
			out += ","
		}
		out += strconv.FormatUint(uint64(dungeon.ID), 10) + ":" + strconv.Itoa(int(dungeon.State))
	}
	return out
}
