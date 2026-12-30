package dnfbridge

import (
	"sort"
	"strconv"
	"strings"
	"time"
)

// 一阶段 → 二阶段推进卡死兜底。
//
// # 现场（2026-11-28 16:43–17:00，卢克团队模式，char 29 / char 2）
//
//   - 16:43:29–16:43:38 一阶段奖励卡已提交（opcode=600），b.PhaseCompleted=true；
//   - 16:53:38 起（[PHASE BREAK TIME] 600s 之后）本应推进到二阶段；
//   - 但 40 分钟日志里**没有任何 phase=1**，二阶段始终没开始；
//   - 期间玩家反复选二阶段副本 5311/5313，全部被
//     currentRaidDungeonSelectionAllowed 里 `b.PhaseCompleted` 拒掉
//     （客户端表现：弹「攻击已开始」但进不去副本）。
//
// # 机制
//
// raid_clock 的推进门槛是：
//
//	if !b.Single && b.Phase == 0 && b.RewardFlow[0] != nil &&
//	   !b.RewardFlow[0].BreakUntil.IsZero() && !now.Before(b.RewardFlow[0].BreakUntil) {
//	       beginCurrentAntonNextPhaseLocked(...)
//	}
//
// 而 BreakUntil 只有在奖励流程"全员卡都已提交"（all=true）时才会被写上
// （raid_reward_flow.go:543-547）。只要有一张卡迟迟没有 Committed，
// BreakUntil 就永远是零值 → 门槛里的 `!IsZero()` 不成立 → **推进被静默跳过，且不记任何日志**；
// 同时 PhaseCompleted 一直为 true，所有选图继续被拒 → 整轮团本卡死。
//
// # 兜底
//
// 超过 [PHASE BREAK TIME] + 120 秒仍未结算时：
//   - 记 f.StalledSettledAt，让 settlementReady / 推进检查放行；
//   - **不动任何奖励卡**：phase0 的 flow 仍留在 s.antonRewardFlows 里（key = instance+phase），
//     advanceCurrentAntonRewardFlows 会继续按原有自动选卡路径发放，不会吞奖励；
//   - 记一条 `dnfbridge raid next phase stalled flow settled` 审计日志，带未提交角色名单，
//     下次现场可直接判读是"谁没交卡"。
const currentRaidNextPhaseStallGrace = 120 * time.Second

// currentRaidNextPhaseStalled 报告是否已经"超过休整期 + 宽限仍未结算"。
func currentRaidNextPhaseStalled(f *currentAntonRewardFlow, completedAt, now time.Time, breakSeconds uint32) bool {
	if f == nil || completedAt.IsZero() || !f.StalledSettledAt.IsZero() {
		return false
	}
	if now.Before(completedAt.Add(time.Duration(breakSeconds)*time.Second + currentRaidNextPhaseStallGrace)) {
		return false
	}
	return !currentRaidRewardFlowSettlementReady(f, now)
}

// currentRaidUncommittedRewardOwners 用逗号分隔列出还没交卡的角色（审计用）。
func currentRaidUncommittedRewardOwners(f *currentAntonRewardFlow) string {
	if f == nil {
		return ""
	}
	ids := make([]string, 0, len(f.Recipients))
	for _, owner := range f.Recipients {
		party, squad := f.Party[owner.CharacterID], f.Squad[owner.CharacterID]
		if party == nil || !party.Committed || f.squadRequired() && (squad == nil || !squad.Committed) {
			ids = append(ids, strconv.Itoa(int(owner.CharacterID)))
		}
	}
	sort.Strings(ids)
	return strings.Join(ids, ",")
}

// forceStalledCurrentRaidNextPhaseLocked 在 raidMu 持有下调用。
// 只做"放行推进"，不写卡、不发奖励；返回是否本次做了兜底。
func (s *Service) forceStalledCurrentRaidNextPhaseLocked(state *runtimeRaidState, now time.Time) bool {
	if s == nil || state == nil || state.Battle == nil {
		return false
	}
	b := state.Battle
	if !b.PhaseCompleted || b.Single || b.Phase != 0 || (b.Mode != 1 && b.Mode != 2) {
		return false
	}
	f := b.RewardFlow[0]
	if !currentRaidNextPhaseStalled(f, b.PhaseCompletedAt, now, b.AntonFlowConfig.PhaseBreakSeconds) {
		return false
	}
	f.StalledSettledAt = now
	if f.FinishedAt.IsZero() {
		f.FinishedAt = now
	}
	f.BreakUntil = now
	s.logInfo("dnfbridge raid next phase stalled flow settled",
		"raid_key", state.RaidKey,
		"instance_id", b.InstanceID,
		"mode", b.Mode,
		"phase", b.Phase,
		"phase_completed_at", b.PhaseCompletedAt.UTC().Format(time.RFC3339),
		"break_seconds", b.AntonFlowConfig.PhaseBreakSeconds,
		"grace_seconds", int(currentRaidNextPhaseStallGrace/time.Second),
		"recipients", len(f.Recipients),
		"uncommitted_owners", currentRaidUncommittedRewardOwners(f),
		"effect", "allow_next_phase_without_waiting_for_uncommitted_reward_cards",
		"rewards", "phase_flow_stays_registered_for_automatic_grant")
	return true
}
