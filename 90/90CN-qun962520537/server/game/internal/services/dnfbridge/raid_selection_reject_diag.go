package dnfbridge

import (
	"strconv"
	"sync"
	"time"
)

// 选图被拒的原因取证（每 10 秒每实例每原因最多一条）。
//
// 为什么需要：currentRaidDungeonSelectionAllowed 有 6 个 `return false`，全部静默。
// 卢克二阶段"地图看得见、点不进去"就是被其中之一挡住，而现场只能看到
// `game-raid-dungeon-selection-rejected dungeon_id=5311`，无法区分是
// 阶段窗口（PhaseCompleted/EnterAfter/Deadline）、卢克光暗路线、还是副本不在本阶段
// 列表/副本状态非 0。这里把判据与关键字段直接打出来。
var raidSelectionDiagLast sync.Map // key string -> time.Time

func raidSelectionDiagThrottled(key string, window time.Duration) bool {
	now := time.Now()
	if v, ok := raidSelectionDiagLast.Load(key); ok {
		if at, ok := v.(time.Time); ok && now.Sub(at) < window {
			return false
		}
	}
	raidSelectionDiagLast.Store(key, now)
	return true
}

func (s *Service) noteCurrentRaidSelectionRejected(b *runtimeRaidBattle, session *gameSession, dungeonID uint32, reason string, dungeonState byte, now time.Time) {
	if s == nil || b == nil {
		return
	}
	key := b.InstanceID + "|" + reason
	if !raidSelectionDiagThrottled(key, 10*time.Second) {
		return
	}
	ids := make([]string, 0, len(b.Dungeons))
	for _, dungeon := range b.Dungeons {
		ids = append(ids, strconv.FormatUint(uint64(dungeon.ID), 10)+":"+strconv.Itoa(int(dungeon.State)))
	}
	charID := uint16(0)
	if session != nil {
		charID = session.selectedCharacterID
	}
	s.logInfo("dnfbridge raid selection rejected",
		"instance_id", b.InstanceID,
		"char_id", charID,
		"dungeon_id", dungeonID,
		"reason", reason,
		"dungeon_state", dungeonState,
		"phase", b.Phase,
		"mode", b.Mode,
		"phase_completed", b.PhaseCompleted,
		"timed_out", b.TimedOut,
		"enter_after", b.EnterAfter.UTC().Format(time.RFC3339),
		"deadline", b.Deadline.UTC().Format(time.RFC3339),
		"server_now", now.UTC().Format(time.RFC3339),
		"phase_dungeons", joinRaidDiagIDs(ids))
}

func joinRaidDiagIDs(ids []string) string {
	out := ""
	for i, id := range ids {
		if i != 0 {
			out += ","
		}
		out += id
	}
	return out
}
