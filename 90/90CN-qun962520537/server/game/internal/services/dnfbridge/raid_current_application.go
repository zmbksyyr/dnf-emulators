package dnfbridge

import (
	"context"
	"strconv"
	"time"

	"longheng.io/server/internal/modules/dnf/dnfenum"
	"longheng.io/server/internal/modules/dnf/party"
	"longheng.io/server/internal/modules/dnf/raid"
	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

type currentRaidApplication struct {
	raidKey   uint32
	raidOwner *runtimeRaidState
	applicant boundGameSessionCharacter
	leader    boundGameSessionCharacter
	waitingUI *raidApplicationWaitingUI
	expires   time.Time
	delivered bool
}

// Current cross-channel UI also uses op820 when both players are on the same
// channel. Admission here is deliberately scoped to that verified case;
// cross-channel approval needs its native channel-handoff owner first.
func (s *Service) handleCurrentRaidApplicationCommand(session *gameSession, op uint16, body []byte) (bool, error) {
	switch dnfenum.CmdPacket(op) {
	case dnfenum.CmdPacketRaidOtherChannelRequestJoin:
		req, err := raid.DecodeCurrentOtherChannelJoinRequest(body)
		if err != nil {
			s.logRaidApplicationResult(session, op, "invalid_layout")
			return true, s.sendRaidCommandFailure(session, op)
		}
		return true, s.handleCurrentRaidApplication(session, op, req)
	case dnfenum.CmdPacketRequestPeer:
		req, err := party.DecodeRequestPeerRequest(body)
		if err != nil || req.Mode != 10 {
			return false, nil
		}
		if session == nil {
			s.logRaidApplicationResult(session, op, "invalid_peer_request")
			return true, s.sendRaidCommandFailure(session, op)
		}
		return true, s.handleCurrentRaidApplication(session, op, raid.CurrentOtherChannelJoinRequest{TargetServer: byte(s.channelAdvertiseID()), TargetCharKey: req.TargetID, TargetChannel: byte(session.channel.ID), ClientValue: req.Value0, NativeValue: req.Value1})
	case dnfenum.CmdPacketResponsePeer:
		req, err := party.DecodeResponsePeerRequest(body)
		if err != nil || req.Mode != 10 {
			return false, nil
		}
		return true, s.handleCurrentRaidApproval(session, op, req)
	default:
		return false, nil
	}
}

func (s *Service) currentRaidApplicantRecord(session *gameSession, req raid.CurrentOtherChannelJoinRequest) (raid.CurrentApplicationRecord, bool) {
	repos, ok := s.repositoryGroup()
	if !ok || repos.Character == nil {
		return raid.CurrentApplicationRecord{}, false
	}
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	m, found, err := dnfrepo.LoadCharacterMirrorStats(ctx, repos.Character, strconv.Itoa(int(selectedCharacterID(session))), dnfrepo.CharacterGrowTypeStatKey)
	if err != nil || !found || m.CharacterID != strconv.Itoa(int(selectedCharacterID(session))) || m.AccountID != s.accountIDForSession(session) || m.Level <= 0 || m.Level > 65535 {
		return raid.CurrentApplicationRecord{}, false
	}
	c := dnfrepo.CharacterRecord{CharacterID: m.CharacterID, AccountID: m.AccountID, Name: m.Name, Job: m.Job, Level: m.Level, Stats: m.Stats}
	return raid.CurrentApplicationRecord{CharKey: selectedCharacterID(session), Server: byte(s.channelAdvertiseID()), Channel: byte(session.channel.ID), Name: c.Name, Level: uint16(c.Level), Job: byte(numericCharacterStat(c.Job)), Grow: characterGrowTypeByte(c), ClientValue: req.ClientValue, NativeValue: req.NativeValue}, true
}

// Bind approval to the exact authenticated socket used for delivery. A live
// non-directory socket is eligible only while it owns the town presence.
func (s *Service) raidApplicationEndpointCurrent(id boundGameSessionCharacter) bool {
	p := id.session
	if p == nil || p.loginRevoked.Load() || !p.loginPacketSeen || !p.accountFromToken || p.gameTransportContext().Err() != nil {
		return false
	}
	s.mu.Lock()
	current := s.currentRaidInvitationIdentityLocked(id)
	canonical := s.gameSessions[id.character] == p
	s.mu.Unlock()
	if !current || canonical {
		return current
	}
	if s.onlinePlayers == nil {
		return false
	}
	info, ok := s.onlinePlayers.PlayerForCharacter(id.character)
	return ok && info.Session == p && (info.ChannelID == 0 || info.ChannelID == p.channel.ID)
}

// A canonical socket can stay live after a different transport takes over the
// leader's UI. Do not finish delivery or approve on the former connection.
// These checks run under the wire lock too, without repository reads or raidMu.
func (s *Service) raidApplicationPairCurrent(p currentRaidApplication) bool {
	if !s.raidApplicationEndpointCurrent(p.applicant) || !s.raidApplicationLeaderCurrent(p) {
		return false
	}
	a, l := p.applicant.session, p.leader.session
	if (a.ctx != nil && a.ctx.Err() != nil) || (l.ctx != nil && l.ctx.Err() != nil) ||
		l.channel.ID != int(byte(p.raidKey>>16)) || a.channel.ID != l.channel.ID || a.channel.Type != l.channel.Type {
		return false
	}
	if p.waitingUI != nil {
		// The exact 667 binding and the resident it superseded were checked
		// above. A replacement resident invalidates that proof immediately.
		return true
	}
	info, ok := s.onlinePlayers.PlayerForCharacter(p.leader.character)
	other := info.Session
	if !ok || other == nil || other == l || other.channel.ID != l.channel.ID || other.channel.Type != l.channel.Type ||
		!other.loginPacketSeen || !other.accountFromToken || other.accountID != l.accountID || other.loginRevoked.Load() || raidApplicationTransportStopped(other) {
		return true
	}
	return !s.currentRaidSessionLiveForCharacter(other, p.leader.character)
}

// Check the same recruitment both before and after the unlocked writes, and
// again at approval. An old application cannot admit into a recreated group.
func (s *Service) raidApplicationOpenLocked(p currentRaidApplication) bool {
	state := p.raidOwner
	if state != nil && state.applicationUI != p.waitingUI {
		if p.waitingUI != nil {
			return false
		}
		if active, ok := s.raidApplicationWaitingBinding(state.applicationUI); ok && active.character == state.LeaderID && active != p.leader {
			return false
		}
	}
	return state != nil && s.raids[p.raidKey] == state && state.RaidKey == p.raidKey && state.LeaderID == p.leader.character &&
		!state.Starting && !state.Started && state.CurrentUIFlags[0] == 0 && len(state.Members) < currentRaidMemberMaximum(*state) &&
		s.runtimeRaidByMemberLocked(p.applicant.character) == nil && p.expires.After(time.Now()) &&
		s.currentRaidInfoContextVisible(p.leader.session, *state) && s.currentRaidInfoContextVisible(p.applicant.session, *state) &&
		s.raidApplicationPairCurrent(p)
}

type raidApplicationFrame struct {
	op   uint16
	body []byte
}

// Seed only the raid UI identity cache. A cross-scene USERINFO mode 8 would
// also include an inspection record. Never publish a roster before approval.
func currentRaidApplicationFrames(op uint16, row raid.CurrentApplicationRecord) ([2]raidApplicationFrame, error) {
	var frames [2]raidApplicationFrame
	profile, err := raid.BuildCurrentRaidProfilesBody([]raid.CurrentProfileRecord{{
		CharKey: row.CharKey, Channel: row.Channel, Server: row.Server,
		Level: row.Level, Job: row.Job, Grow: row.Grow, Name: row.Name,
	}})
	if err != nil {
		return frames, err
	}
	frames[0] = raidApplicationFrame{raid.CurrentRaidProfilesMsgID, profile}
	if dnfenum.CmdPacket(op) == dnfenum.CmdPacketRequestPeer {
		// Inbound display hints do not grant membership. Keep the two reserved
		// outbound words zero, as on the current mode-10 invitation path.
		notice := party.BuildRequestPeerNotice(row.CharKey, party.RequestPeerRequest{Mode: 10, Value0: row.ClientValue, Value1: row.NativeValue})
		frames[1] = raidApplicationFrame{7, notice}
	} else {
		notice, err := raid.BuildCurrentRaidApplicationBody(row)
		if err != nil {
			return frames, err
		}
		frames[1] = raidApplicationFrame{raid.CurrentRaidApplicationMsgID, notice}
	}
	return frames, nil
}

// Keep the profile and prompt adjacent on one UI connection. A nil transport
// error alone can also mean an exited channel, a batch or a filtered frame.
func (s *Service) writeCurrentRaidApplication(p currentRaidApplication, frames [2]raidApplicationFrame) bool {
	leader := p.leader.session
	// Only a scene still being assembled can defer this pair. Never retry a
	// wire failure or a partial pair, and never acknowledge a buffered frame.
	deadline := time.Now().Add(80 * time.Millisecond)
	for {
		busy, delivered := false, false
		err := s.withGameWire(leader, func() error {
			if leader.nativeResultDelivery != nil {
				return nil
			}
			if leader.channelSceneBatch != nil {
				busy = true
				return nil
			}
			for _, frame := range frames {
				if !s.raidApplicationPairCurrent(p) {
					return nil
				}
				outcome, err := s.sendGameUpperRawClassCodecLockedWithOutcome(leader, frame.op, frame.body, 0, true)
				if err != nil || outcome != upperPacketWritten {
					return err
				}
			}
			delivered = true
			return nil
		})
		if err != nil || !busy {
			return err == nil && delivered
		}
		if time.Until(deadline) < 5*time.Millisecond {
			return false
		}
		select {
		case <-leader.gameTransportContext().Done():
			return false
		case <-p.applicant.session.gameTransportContext().Done():
			return false
		case <-time.After(5 * time.Millisecond):
		}
		s.raidMu.Lock()
		current := s.currentRaidApplications[p.applicant.character] == p && s.raidApplicationOpenLocked(p)
		s.raidMu.Unlock()
		if !current || !time.Now().Before(deadline) {
			return false
		}
	}
}

// Keep the result visible even when raw packet logging is disabled. Only
// fixed operation names and the channel number belong in this diagnostic.
func (s *Service) logRaidApplicationResult(session *gameSession, op uint16, result string) {
	if session != nil {
		s.logInfo("dnfbridge raid application", "channel_id", session.channel.ID, "op", op, "result", result)
	}
}

func (s *Service) handleCurrentRaidApplication(session *gameSession, op uint16, req raid.CurrentOtherChannelJoinRequest) error {
	applicant, bound := s.currentRaidLocalIdentity(session)
	if !bound || !s.raidApplicationEndpointCurrent(applicant) || session.channel.ID <= 0 || session.channel.ID > 255 || s.channelAdvertiseID() < 0 || s.channelAdvertiseID() > 255 || req.TargetServer != byte(s.channelAdvertiseID()) || req.TargetChannel != byte(session.channel.ID) || req.TargetCharKey == applicant.character {
		s.logRaidApplicationResult(session, op, "invalid_context")
		return s.sendRaidCommandFailure(session, op)
	}
	leader, waitingUI, online := s.raidApplicationLeaderBinding(session, req.TargetCharKey)
	if !online {
		s.logRaidApplicationResult(session, op, "leader_unavailable")
		s.logGameEvent(session, "game-current-raid-application-rejected", "reason", "leader_unavailable", "leader", req.TargetCharKey, "type", op)
		return s.sendRaidCommandFailure(session, op)
	}
	row, found := s.currentRaidApplicantRecord(session, req)
	frames, err := currentRaidApplicationFrames(op, row)
	if !found || err != nil {
		s.logRaidApplicationResult(session, op, "invalid_profile")
		return s.sendRaidCommandFailure(session, op)
	}
	s.raidMu.Lock()
	target := s.runtimeRaidByMemberLocked(leader.character)
	if target == nil || row.CharKey != applicant.character {
		s.raidMu.Unlock()
		s.logRaidApplicationResult(session, op, "target_changed")
		return s.sendRaidCommandFailure(session, op)
	}
	now := time.Now()
	pending := currentRaidApplication{raidKey: target.RaidKey, raidOwner: target, applicant: applicant, leader: leader, waitingUI: waitingUI, expires: now.Add(2 * time.Minute)}
	if !s.raidApplicationOpenLocked(pending) {
		s.raidMu.Unlock()
		s.logRaidApplicationResult(session, op, "not_recruiting_or_changed")
		return s.sendRaidCommandFailure(session, op)
	}
	if s.currentRaidApplications == nil {
		s.currentRaidApplications = make(map[uint16]currentRaidApplication)
	}
	for id, pending := range s.currentRaidApplications {
		if !pending.expires.After(now) {
			delete(s.currentRaidApplications, id)
		}
	}
	s.currentRaidApplications[applicant.character] = pending
	s.raidMu.Unlock()
	delivered := s.writeCurrentRaidApplication(pending, frames)
	s.raidMu.Lock()
	current := s.currentRaidApplications[applicant.character] == pending
	if !delivered || !current || !s.raidApplicationOpenLocked(pending) {
		if current {
			delete(s.currentRaidApplications, applicant.character)
		}
		s.raidMu.Unlock()
		if !delivered {
			s.logRaidApplicationResult(session, op, "prompt_not_written")
		} else {
			s.logRaidApplicationResult(session, op, "changed_during_delivery")
		}
		return s.sendRaidCommandFailure(session, op)
	}
	pending.delivered = true
	s.currentRaidApplications[applicant.character] = pending
	s.raidMu.Unlock()
	s.logRaidApplicationResult(session, op, "prompt_written")
	// Current 01FC373E (op10) and 01FC2430 (op820) success branches
	// consume no additional body. Do not append historical peer-ACK tails.
	ack := []byte{1}
	s.logGameEvent(session, "game-current-raid-application-pending", "raid_key", pending.raidKey, "applicant", applicant.character, "leader", leader.character, "notification", frames[1].op)
	return s.sendGameUpperRawClassCodec(session, op, ack, 1, true)
}

func (s *Service) handleCurrentRaidApproval(session *gameSession, op uint16, req party.ResponsePeerRequest) error {
	leader, bound := s.currentRaidLocalIdentity(session)
	if !bound || req.Value != 0 {
		return s.sendRaidCommandFailure(session, op)
	}

	s.raidMu.Lock()
	pending, found := s.currentRaidApplications[req.TargetID]
	s.raidMu.Unlock()
	applicant := pending.applicant.session
	// Repository latency must not hold the shared raid lock. The exact pending
	// capability, raid object and both bindings are checked again at commit.
	if !found || !pending.delivered || pending.leader != leader || !s.raidApplicationLeaderCurrent(pending) || !pending.expires.After(time.Now()) || applicant == nil || !s.raidApplicationEndpointCurrent(pending.applicant) || !s.currentRaidSessionAuthorized(applicant) {
		return s.sendRaidCommandFailure(session, op)
	}
	row, available := s.currentRaidApplicantRecord(applicant, raid.CurrentOtherChannelJoinRequest{})
	if !available {
		return s.sendRaidCommandFailure(session, op)
	}
	s.raidMu.Lock()
	state := pending.raidOwner
	if s.currentRaidApplications[req.TargetID] != pending || row.CharKey != pending.applicant.character || !s.raidApplicationOpenLocked(pending) {
		s.raidMu.Unlock()
		return s.sendRaidCommandFailure(session, op)
	}
	s.mu.Lock()
	if applicant.loginRevoked.Load() || session.loginRevoked.Load() || !s.currentRaidInvitationIdentityLocked(pending.applicant) || !s.currentRaidInvitationIdentityLocked(pending.leader) {
		s.mu.Unlock()
		s.raidMu.Unlock()
		return s.sendRaidCommandFailure(session, op)
	}
	member, placed := s.appendRuntimeRaidMemberWithLegalGroupLocked(state, runtimeRaidMemberState{CharID: row.CharKey, Name: row.Name, Level: uint32(row.Level), Job: row.Job, GrowType: row.Grow, UserState: 1, HPPercent: 100, MPPercent: 100})
	if !placed {
		s.mu.Unlock()
		s.raidMu.Unlock()
		return s.sendRaidCommandFailure(session, op)
	}
	delete(s.currentRaidApplications, req.TargetID)
	s.mu.Unlock()
	snapshot := cloneRuntimeRaidState(*state)
	s.raidMu.Unlock()
	s.logRaidApplicationResult(session, op, "approved")
	s.logGameEvent(session, "game-current-raid-application-approved", "raid_key", snapshot.RaidKey, "applicant", req.TargetID, "leader", leader.character, "member_count", len(snapshot.Members), "group_index", member.GroupIndex, "slot_order", member.SlotOrder)
	return s.deliverCurrentRaidJoin(state, snapshot, pending.leader, pending.applicant, leader, op, req.TargetID)
}

// Both application approval and invitation acceptance commit membership before
// the first write. A failed recipient must not prevent the remaining members
// from seeing that commit, or make the command loop close a healthy responder.
func (s *Service) deliverCurrentRaidJoin(owner *runtimeRaidState, snapshot runtimeRaidState, leader, joined, responder boundGameSessionCharacter, op, target uint16) error {
	// A second approval or a leader leaving can change the roster during
	// either write. Use the latest roster of this same raid only while the
	// newly admitted character is still in it. No IO runs under raidMu.
	refresh := func() bool {
		s.raidMu.Lock()
		defer s.raidMu.Unlock()
		live := s.raids[snapshot.RaidKey]
		if live == nil || live != owner || live.Started != snapshot.Started || runtimeRaidMemberIndex(*live, joined.character) < 0 {
			return false
		}
		if live.rosterGeneration != snapshot.rosterGeneration || live.LeaderID != snapshot.LeaderID {
			snapshot = cloneRuntimeRaidState(*live)
		}
		return true
	}
	ack := append([]byte{1}, party.BuildResponsePeerAckPayload(target, 10)...)
	commandErr := s.sendGameUpperRawClassCodec(responder.session, op, ack, 1, true)
	if commandErr != nil {
		s.failRuntimeRaidRecipient(responder.session, "join_ack", commandErr)
	}
	if !refresh() {
		return commandErr
	}
	if s.raidApplicationEndpointCurrent(joined) && s.currentRaidInfoContextVisible(joined.session, snapshot) {
		if err := s.sendRuntimeRaidMetadata(joined.session, snapshot, 2); err != nil {
			s.failRuntimeRaidRecipient(joined.session, "join_member_metadata", err)
			if joined == responder {
				commandErr = err
			}
		}
	}
	if !refresh() {
		return commandErr
	}
	refreshErr := s.broadcastRuntimeRaidJoinRefresh(snapshot, joined.character, leader, joined)
	if commandErr != nil {
		return commandErr
	}
	return refreshErr
}
