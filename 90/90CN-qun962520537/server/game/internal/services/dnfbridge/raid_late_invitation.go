package dnfbridge

import (
	"errors"
	"strconv"
	"strings"
	"time"

	"longheng.io/server/internal/modules/dnf/party"
	"longheng.io/server/internal/modules/dnf/raid"
)

// An invitation covers exactly the phase and reward terms shown to its recipient.
// A pre-start invitation must never turn into consent to pay after a start.
type lateRaidWindow struct {
	instance  string
	attempt   uint64
	mode      byte
	phase     byte
	completed bool
}

func lateRaidWindowFor(b *runtimeRaidBattle) lateRaidWindow {
	return lateRaidWindow{b.InstanceID, currentRaidAdmissionEpoch(b), b.Mode, b.Phase, b.PhaseCompleted}
}

func (w lateRaidWindow) noRewards() bool { return w.phase == 1 || w.completed }

// Only ordinary two-phase Anton and Luke teams use the 2018 invitation rules.
// Keep disconnect reservations and the historical paid roster intact, even
// after a voluntary departure. Reconnect uses the existing member path.
func (s *Service) lateRaidOpenLocked(st *runtimeRaidState, leader, guest boundGameSessionCharacter, now time.Time) bool {
	if s.options.currentClientVersion != "official-24.9" || st == nil || !st.CurrentLayout || st.Starting || !st.Started ||
		st.CurrentUIFlags[0] != 0 || st.RouteOrRaidType > 1 || st.LeaderID != leader.character ||
		s.raids[st.RaidKey] != st || leader.session == nil || guest.session == nil || guest.character == 0 ||
		runtimeRaidMemberIndex(*st, leader.character) < 0 || s.runtimeRaidByMemberLocked(guest.character) != nil ||
		!s.currentRaidInfoContextVisible(leader.session, *st) || !s.currentRaidInfoContextVisible(guest.session, *st) {
		return false
	}
	b := st.Battle
	if b == nil || b.Single || b.FiendWar != nil || b.InstanceID == "" || b.Mode != st.RouteOrRaidType+1 ||
		b.ChannelID != guest.session.channel.ID || b.ChannelType != guest.session.channel.Type ||
		b.TimedOut || b.Phase > 1 || !currentRaidHasTwoPhaseProgram(b) || b.Anton.Phase() != int(b.Phase) ||
		b.Anton.PhaseCleared() != b.PhaseCompleted || b.EntryDebit == nil || b.EntryDebit.InstanceID != b.InstanceID ||
		b.EntryDebit.Mode != b.Mode || b.EntryDebit.ItemID == 0 || b.EntryDebit.Count <= 0 || b.MemberGroups == nil ||
		b.MemberAccounts[leader.character] == "" || b.MemberAccounts[leader.character] != strings.TrimSpace(leader.session.accountID) {
		return false
	}
	if b.PhaseCompleted {
		// Wait for the winners to freeze. Never change a reward selection in flight.
		f := b.RewardFlow[0]
		if b.Phase != 0 || f == nil || f.InstanceID != b.InstanceID || f.Phase != 0 || f.Mode != b.Mode || f.FinishedAt.IsZero() {
			return false
		}
	} else if !now.Before(b.Deadline) || b.RewardFlow[b.Phase] != nil {
		return false
	}
	if _, held := s.currentRaidDisconnects[guest.character]; held {
		return false
	}
	account := strings.TrimSpace(guest.session.accountID)
	if account == "" || len(st.Members) >= lateRaidCapacity(b.Mode) {
		return false
	}
	for id, owner := range b.MemberAccounts {
		if owner == account || id == guest.character {
			return false
		}
	}
	return true
}

func lateRaidCapacity(mode byte) int {
	if mode == 2 {
		return 8
	}
	return raid.MaxAttackPartyMembers
}

// A guest may inspect the leader via 889 only while this precise invitation
// remains live. It does not give an outsider a general read or join capability.
func (s *Service) lateRaidPendingLocked(st *runtimeRaidState, leader, guest boundGameSessionCharacter, now time.Time) bool {
	p, ok := s.currentRaidInvitations[guest.character]
	return ok && p.lateShown && p.late.instance != "" && p.raidOwner == st && st != nil && st.RaidKey == p.raidKey &&
		p.inviter == leader && p.recipient == guest && p.expires.After(now) &&
		s.lateRaidOpenLocked(st, leader, guest, now) && p.late == lateRaidWindowFor(st.Battle)
}

func (s *Service) sendLateRaidInvitation(p currentRaidInvitation, op uint16, req party.RequestPeerRequest) error {
	message := "攻坚已开始，接受邀请将消耗本团入场材料，奖励按加入后实际通关记录结算。"
	if p.late.noRewards() {
		message = "本团已通关第一阶段，加入将消耗入场材料，本次攻坚无法获得翻牌奖励。"
	}
	// Serialize the private warning and the original mode-10 notice. Filtered
	// or deferred writes must not authorize a later charge.
	guest := p.recipient.session
	written := false
	err := s.withGameWire(guest, func() error {
		if guest.channelSceneBatch != nil || guest.nativeResultDelivery != nil {
			return nil
		}
		for _, frame := range []raidApplicationFrame{
			{currentAreaChatNotifyOpcode, buildCurrentSystemChatTextBody(gmEncodeSystemChatText(message))},
			{7, party.BuildRequestPeerNotice(p.inviter.character, req)},
		} {
			if !s.raidApplicationEndpointCurrent(p.recipient) || !s.raidApplicationEndpointCurrent(p.inviter) {
				return nil
			}
			outcome, err := s.sendGameUpperRawClassCodecLockedWithOutcome(guest, frame.op, frame.body, 0, true)
			if err != nil || outcome != upperPacketWritten {
				return err
			}
		}
		written = true
		return nil
	})
	s.raidMu.Lock()
	id := p.recipient.character
	valid := false
	if s.currentRaidInvitations[id] == p {
		now := time.Now()
		if err == nil && written && p.expires.After(now) && s.lateRaidOpenLocked(p.raidOwner, p.inviter, p.recipient, now) && p.late == lateRaidWindowFor(p.raidOwner.Battle) {
			p.lateShown = true
			s.currentRaidInvitations[id] = p
			valid = true
		} else {
			delete(s.currentRaidInvitations, id)
		}
	}
	s.raidMu.Unlock()
	if !valid {
		return s.sendRaidCommandFailure(p.inviter.session, op)
	}
	return s.sendGameUpperRawClassCodec(p.inviter.session, op, []byte{1}, 1, true)
}

func (s *Service) acceptLateRaidInvitation(p currentRaidInvitation, op uint16, row raid.CurrentApplicationRecord, snapshot runtimeRaidState) error {
	guest := p.recipient.session
	state, changes, err := s.commitLateRaidInvitation(p, row, snapshot)
	if err != nil {
		s.logRaidApplicationResult(guest, op, "late_admission_rejected")
		if ackErr := s.sendRaidCommandFailure(guest, op); ackErr != nil {
			return ackErr
		}
		msg := "无法中途加入，请确认入场材料、前置任务、攻坚次数和队伍状态。"
		var detail *raidStartRejection
		if errors.As(err, &detail) {
			msg = detail.message
		}
		return s.sendGameUpperRawClass(guest, currentAreaChatNotifyOpcode, buildCurrentSystemChatTextBody(gmEncodeSystemChatText(msg)), 0)
	}
	// Membership and debit are final before delivery. A failed socket can
	// reconnect to this same instance, never restart admission or the movie.
	s.logRaidApplicationResult(guest, op, "late_admission_committed")
	s.markCurrentRaidSessionRestore(guest, p.recipient.character)
	err = s.deliverCurrentRaidJoin(p.raidOwner, state, p.inviter, p.recipient, p.recipient, op, p.inviter.character)
	s.postRuntimeRaidEntryCostInventoryChanges(guest, state, changes)
	if err == nil && s.boundGameSessionCharacterCurrent(p.recipient) {
		err = s.restoreCurrentRaidSessionProjection(guest, "raid_late_invitation")
	}
	s.queueCurrentRaidDungeonProgress(state)
	return err
}

// A helper's genuine final clears still count toward the participation limit.
// No helper receives a manual/automatic card. A helper-only victory has a
// weekly receipt but no grant work, and must not stall the settlement worker.
func lateRaidOnlyHelpers(state runtimeRaidState) bool {
	b := state.Battle
	if b == nil || len(b.LateNoRewards) == 0 || b.Phase != 1 || b.Single || b.FiendWar != nil {
		return false
	}
	cmd, err := prepareCurrentRaidFinalWeeklyCommand(state)
	if err != nil || len(cmd.Members) == 0 {
		return false
	}
	for _, member := range cmd.Members {
		id, err := strconv.ParseUint(member.CharacterID, 10, 16)
		if err != nil || !b.LateNoRewards[uint16(id)] || b.MemberAccounts[uint16(id)] != member.AccountID {
			return false
		}
	}
	return true
}
