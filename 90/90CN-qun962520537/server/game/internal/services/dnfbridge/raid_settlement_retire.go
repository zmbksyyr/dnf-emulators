package dnfbridge

import "time"

const raidSettlementRetention = 30 * time.Minute

func currentRaidBattleTerminal(b *runtimeRaidBattle) bool {
	return b != nil && (b.TimedOut || b.PhaseCompleted && (b.Single || b.Phase == 1 || b.FiendWar != nil))
}

func currentRaidBattleTerminalTime(b *runtimeRaidBattle) time.Time {
	if !currentRaidBattleTerminal(b) {
		return time.Time{}
	}
	if !b.TimedOut {
		return b.PhaseCompletedAt
	}
	if !b.FiendWarEndedAt.IsZero() {
		return b.FiendWarEndedAt
	}
	return b.Deadline
}

// Caller holds raidMu. Durable idempotency receipts remain in the repository.
// Pending work and current battles retain their in-memory replay state.
func (s *Service) retireCurrentRaidSettlementsLocked(now time.Time) {
	s.retireCurrentRaidSettlementsExceptLocked(now, nil)
}

// An instance that failed to freeze a receipt in this pass must survive for
// retry. An unrelated raid can still retire in the same clock tick.
func (s *Service) retireCurrentRaidSettlementsExceptLocked(now time.Time, blocked map[string]bool) {
	if s.raidWeeklyWorkRunning || s.antonRewardWorkRunning {
		return
	}
	active := make(map[string]bool)
	var empty []uint32
	for key, state := range s.raids {
		if state == nil || state.Battle == nil {
			continue
		}
		b := state.Battle
		ended := currentRaidBattleTerminalTime(b)
		if state.Started && !state.Starting && len(state.Members) == 0 && b.InstanceID != "" && !blocked[b.InstanceID] && !ended.IsZero() && now.Sub(ended) > raidSettlementRetention {
			empty = append(empty, key)
			continue
		}
		active[b.InstanceID] = true
	}
	retainedFlows := make(map[string]bool)
	for key, f := range s.antonRewardFlows {
		if f == nil {
			delete(s.antonRewardFlows, key)
			continue
		}
		if !f.FinishedAt.IsZero() && now.Sub(f.FinishedAt) > raidSettlementRetention && !now.Before(f.BreakUntil) && !active[f.InstanceID] && !f.pendingStalledCards() {
			delete(s.antonRewardFlows, key)
		} else {
			retainedFlows[f.InstanceID] = true
		}
	}
	for key, intent := range s.raidWeeklyIntents {
		if intent != nil && intent.Committed && !intent.Running && !intent.CommittedAt.IsZero() &&
			now.Sub(intent.CommittedAt) > raidSettlementRetention && !active[key] && !retainedFlows[key] {
			delete(s.raidWeeklyIntents, key)
		}
	}
	for _, key := range empty {
		instance := s.raids[key].Battle.InstanceID
		if !active[instance] && !retainedFlows[instance] && s.raidWeeklyIntents[instance] == nil {
			delete(s.raids, key)
		}
	}
}
