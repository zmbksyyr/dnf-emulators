package dnfbridge

import (
	"time"
)

// 取证：二阶段推进被"等待区校验"挡住时的节流日志。
//
// 背景（2026-11-28 卢克，char 29 / char 2，全程两人无进出）：
//
//	一阶段通关后 b.PhaseCompleted=true，raid_clock 每秒尝试推进；
//	beginCurrentAntonNextPhaseLocked 在 requireRaidStartWaitingArea 处返回
//	errCurrentRaidMembersOutsideWaitingArea，而 raid_clock 特意把这条错误排除在
//	错误收集之外（`err != nil && !stderrors.Is(err, errCurrentRaidMembersOutsideWaitingArea)`），
//	于是**每秒失败一次、一条日志都没有**，二阶段永不开启，选图全被 PhaseCompleted 拒。
//
// 本文件只做取证，不改任何行为：把同样的失败以 30 秒节流打一条 WARN，
// 带上 outside 名单与等待区作用域字段，便于一次性定位是哪个成员、哪一项不匹配
// （Instance / RaidBattleInstance / Session / Channel-Town-Area）。
const currentRaidNextPhaseWarnInterval = 30 * time.Second

// warnCurrentRaidNextPhaseWaitingAreaLocked 在 raidMu 持有下调用。
func (s *Service) warnCurrentRaidNextPhaseWaitingAreaLocked(state runtimeRaidState, err error, now time.Time) {
	if s == nil || state.Battle == nil {
		return
	}
	b := state.Battle
	if s.raidNextPhaseWarnAt == nil {
		s.raidNextPhaseWarnAt = make(map[string]time.Time)
	}
	key := b.InstanceID
	if last, seen := s.raidNextPhaseWarnAt[key]; seen && now.Sub(last) < currentRaidNextPhaseWarnInterval {
		return
	}
	s.raidNextPhaseWarnAt[key] = now

	members := ""
	if rejection, ok := err.(*raidStartRejection); ok && rejection != nil {
		if len(rejection.members) != 0 {
			members = formatCurrentRaidMemberIDs(rejection.members)
		}
	}
	s.logWarn("raid next phase waiting area deferred",
		"raid_key", state.RaidKey,
		"instance_id", key,
		"phase", b.Phase,
		"phase_completed", b.PhaseCompleted,
		"channel_id", b.ChannelID,
		"channel_type", b.ChannelType,
		"member_count", len(state.Members),
		"outside_members", members,
		"waiting_area_required", true,
		"throttle_seconds", int(currentRaidNextPhaseWarnInterval/time.Second),
		"effect", "phase_advance_blocked_by_waiting_area",
		"error", err,
	)
}

// formatCurrentRaidMemberIDs 把角色 id 列表渲染成 "29,2" 便于 grep。
func formatCurrentRaidMemberIDs(ids []uint16) string {
	out := ""
	for i, id := range ids {
		if i != 0 {
			out += ","
		}
		out += itoa16(id)
	}
	return out
}

func itoa16(v uint16) string {
	if v == 0 {
		return "0"
	}
	var buf [5]byte
	i := len(buf)
	for v > 0 {
		i--
		buf[i] = byte('0' + v%10)
		v /= 10
	}
	return string(buf[i:])
}
