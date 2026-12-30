package dnfbridge

import (
	"context"
	"fmt"
	"strconv"
	"time"

	"longheng.io/server/internal/modules/dnf/raid"
	repo "longheng.io/server/internal/modules/dnf/repository"
)

// Plan an independent waiting-room seat. The ordinary-party slot and the
// frozen reward group may differ. A departed, qualified player keeps their
// card, so neither that seat nor its four-card capacity can be reused.
func planLateRaidSeat(st *runtimeRaidState, member runtimeRaidMemberState, maximum int) (runtimeRaidMemberState, byte, bool) {
	b := st.Battle
	maximum = min(maximum, lateRaidCapacity(b.Mode))
	if maximum <= 0 || len(st.Members) >= maximum || b.AntonRewards == nil || len(b.AntonRewards.Phases) != 2 || b.Phase > 1 {
		return member, 0, false
	}
	group, slot, ok := nextRuntimeRaidMemberPlacement(*st, member.CharID)
	maxGroup := byte((maximum + runtimeRaidGroupSize - 1) / runtimeRaidGroupSize)
	if !ok || group == 0 || group > maxGroup {
		return member, 0, false
	}
	member.GroupIndex, member.SlotOrder, member.OrdinaryPartySolo = group, slot, true
	reserved := make(map[byte]int)
	used := 0
	for id, g := range b.MemberGroups {
		// In the phase break the first reward roster is already immutable.
		// Only live members can earn new second-phase clears after the break.
		if runtimeRaidMemberIndex(*st, id) < 0 && (b.PhaseCompleted || b.MemberClears[id] == 0) {
			continue
		}
		used++
		reserved[g]++
	}
	if used >= raid.MaxAttackPartyMembers {
		return member, 0, false
	}
	if reserved[group] < runtimeRaidGroupSize {
		return member, group, true
	}
	for g := byte(1); g <= maxGroup; g++ {
		if reserved[g] < runtimeRaidGroupSize {
			return member, g, true
		}
	}
	return member, 0, false
}

func (s *Service) commitLateRaidInvitation(p currentRaidInvitation, row raid.CurrentApplicationRecord, snapshot runtimeRaidState) (runtimeRaidState, raidEntryCostChanges, error) {
	guest, id := p.recipient.session, p.recipient.character
	var empty runtimeRaidState
	if guest == nil || row.CharKey != id || row.Channel != byte(guest.channel.ID) || snapshot.Battle == nil ||
		snapshot.Battle.EntryDebit == nil || p.late != lateRaidWindowFor(snapshot.Battle) || !s.currentRaidAuthenticated(guest) {
		return empty, nil, fmt.Errorf("late raid owner changed")
	}
	account := s.accountIDForSession(guest)
	member := runtimeRaidMemberState{CharID: id, Name: row.Name, Level: uint32(row.Level), Job: row.Job, GrowType: row.Grow, UserState: 1, HPPercent: 100, MPPercent: 100}
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	rule, err := s.currentRaidAdmissionRule(guest)
	if err != nil {
		return empty, nil, err
	}
	// Keep the exact same instance receipt, including the original PaidAt.
	// QueryEntryRefund compares that value to the instance-wide refund policy.
	debit := *snapshot.Battle.EntryDebit
	if debit.ItemID != rule.ItemID || debit.Count != rule.Count || rule.MaximumMembers < 1 || rule.MaximumMembers > raid.MaxAttackPartyMembers {
		return empty, nil, fmt.Errorf("late raid entry policy changed")
	}
	policy, err := currentRaidWeeklyPolicy()
	if err != nil {
		return empty, nil, err
	}
	daily, err := s.currentRaidDailyRule(debit.Mode)
	if err != nil {
		return empty, nil, err
	}
	// Validate just the new owner. All earlier owners have already paid.
	entry := snapshot
	entry.Members = []runtimeRaidMemberState{member}
	holdings, err := s.currentRaidHoldingRequirements(ctx, guest, entry)
	if err != nil {
		return empty, nil, err
	}
	manager := s.runtimePartyManagerForService()
	if _, grouped := manager.SnapshotByUser(id, 0); grouped {
		return empty, nil, &raidStartRejection{message: "请先退出原小队再接受攻坚邀请"}
	}

	// The existing inventory transaction stages only one owner's ticket,
	// entry receipt and daily counter. Check the live owner immediately before
	// commit. Never wait for a raid/session lock under repository row locks.
	var state *runtimeRaidState
	var rewardGroup byte
	locked := false
	defer func() {
		if locked {
			s.mu.Unlock()
			s.raidMu.Unlock()
		}
	}()
	beforeCommit := func(paid []repo.CharacterRecord) error {
		if len(paid) != 1 || paid[0].AccountID != account || paid[0].CharacterID != strconv.Itoa(int(id)) {
			return fmt.Errorf("late raid payer changed")
		}
		now := time.Now()
		used, err := raid.WeeklyClears(paid[0], debit.Mode, now, policy)
		if err != nil {
			return err
		}
		if used >= snapshot.Battle.Configuration.WeeklyClearLimit {
			return &raidStartRejection{message: "本周攻坚通关次数已达上限", cause: raid.ErrWeeklyClearLimit}
		}
		if !s.raidMu.TryLock() {
			return fmt.Errorf("late raid roster busy")
		}
		if !s.mu.TryLock() {
			s.raidMu.Unlock()
			return fmt.Errorf("late raid bindings busy")
		}
		locked = true
		state = s.raids[p.raidKey]
		if ctx.Err() != nil || s.currentRaidInvitations[id] != p ||
			!s.currentRaidInvitationIdentityLocked(p.inviter) || !s.currentRaidInvitationIdentityLocked(p.recipient) ||
			s.gameSessions[id] != guest || s.accountIDForSession(guest) != account ||
			!s.lateRaidPendingLocked(state, p.inviter, p.recipient, now) || *state.Battle.EntryDebit != debit ||
			state.Battle.Configuration.WeeklyClearLimit != snapshot.Battle.Configuration.WeeklyClearLimit {
			return fmt.Errorf("late raid invitation changed before commit")
		}
		if _, grouped := manager.SnapshotByUser(id, 0); grouped {
			return fmt.Errorf("late raid guest joined another party")
		}
		if err := state.Battle.GMRule.admit(now, len(state.Members)+1); err != nil {
			return err
		}
		if err := state.Battle.GMRule.admitRewards(paid[0].Stats, debit.Mode, id, now, policy); err != nil {
			return err
		}
		var placed bool
		member, rewardGroup, placed = planLateRaidSeat(state, member, rule.MaximumMembers)
		if !placed {
			return &raidStartRejection{message: "本团已没有可用席位"}
		}
		return nil
	}
	key := strconv.Itoa(int(id))
	_, changes, err := s.consumeRaidEntryCostChecked(ctx, []string{key}, key, account, rule, daily, &debit, beforeCommit, holdings...)
	if err != nil {
		return empty, nil, err
	}
	// No fallible operations remain. The reservation holds both owners through
	// DB commit and membership publication. Do not fabricate a dungeon run,
	// past clear or Luke route. The first real map entry owns those records.
	b := state.Battle
	b.MemberAccounts[id] = account
	b.MemberGroups[id] = rewardGroup
	if p.late.noRewards() {
		if b.LateNoRewards == nil {
			b.LateNoRewards = make(map[uint16]bool)
		}
		b.LateNoRewards[id] = true
	}
	s.appendRuntimeRaidMemberLocked(state, member)
	delete(s.currentRaidInvitations, id)
	delete(s.currentRaidApplications, id)
	b.ProgressVersion++
	return cloneRuntimeRaidState(*state), changes, nil
}
