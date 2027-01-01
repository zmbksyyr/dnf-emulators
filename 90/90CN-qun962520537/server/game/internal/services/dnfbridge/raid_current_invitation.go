package dnfbridge

import (
	"longheng.io/server/internal/modules/dnf/dnfenum"
	"longheng.io/server/internal/modules/dnf/party"
	"longheng.io/server/internal/modules/dnf/raid"
	"time"
)

const currentRaidPeerCheckOp uint16 = 889

type currentRaidInvitation struct {
	raidKey   uint32
	raidOwner *runtimeRaidState
	inviter   boundGameSessionCharacter
	recipient boundGameSessionCharacter
	expires   time.Time
	late      lateRaidWindow
	lateShown bool
}

// Actual player menu135 sends op10/mode10 from a leader to an unassigned
// target. The same mode sent by an unassigned source remains an application.
// The cross-context op820/handoff invitation contract is not enabled here.
func (s *Service) handleCurrentRaidInvitationCommand(session *gameSession, op uint16, body []byte) (bool, error) {
	if op == currentRaidPeerCheckOp {
		return true, s.handleCurrentRaidPeerCheck(session, op, body)
	}
	switch dnfenum.CmdPacket(op) {
	case dnfenum.CmdPacketRequestPeer:
		req, err := party.DecodeRequestPeerRequest(body)
		if err != nil {
			// A recognizable current mode10 from an actual raid member must
			// not silently fall through after a strict length rejection.
			if len(body) > 2 && body[2] == 10 {
				s.raidMu.Lock()
				owned := s.runtimeRaidByMemberLocked(selectedCharacterID(session)) != nil
				s.raidMu.Unlock()
				if owned {
					return true, s.sendRaidCommandFailure(session, op)
				}
			}
			return false, nil
		}
		if req.Mode != 10 {
			return false, nil
		}
		s.raidMu.Lock()
		state := s.runtimeRaidByMemberLocked(selectedCharacterID(session))
		owned := state != nil
		s.raidMu.Unlock()
		if !owned {
			return false, nil
		}
		return true, s.handleCurrentRaidInvitation(session, op, req)
	case dnfenum.CmdPacketResponsePeer:
		req, err := party.DecodeResponsePeerRequest(body)
		if err != nil || req.Mode != 10 {
			return false, nil
		}
		s.raidMu.Lock()
		// A recruiting leader may have an old, unanswered invitation. Its
		// mode-10 reply now belongs to the application approval handler.
		id := selectedCharacterID(session)
		_, pending := s.currentRaidInvitations[id]
		if state := s.runtimeRaidByMemberLocked(id); state != nil && state.LeaderID == id {
			pending = false
		}
		s.raidMu.Unlock()
		if !pending {
			return false, nil
		}
		return true, s.handleCurrentRaidInvitationAcceptance(session, op, req)
	default:
		return false, nil
	}
}

// 本树旧版 currentRaidInvitationPeers 把"城镇存在记录的 Session 必须逐指针等于
// 角色目录 owner"当作同屏判据。双传输（同一角色多条活 game 传输）场景下目录
// owner 可能是辅助连接，于是"两人都在攻坚频道"会被判成不同屏，raid 族失败码 3
// 让客户端显示"对方已退出游戏"。判据已收口到 raid_peer_session.go 的
// currentRaidInvitationPeers：同频道 + 两端会话活着且授权 + 城镇存在记录属于
// 该角色的任一活传输；不再要求目录 owner 指针相等，也不把城镇区域当判据。
func (s *Service) handleCurrentRaidPeerCheck(session *gameSession, op uint16, body []byte) error {
	req, err := raid.DecodeCurrentPeerCheckRequest(body)
	if err != nil || !s.currentRaidSessionAuthorized(session) || session.channel.ID <= 0 || session.channel.ID > 255 || s.channelAdvertiseID() < 0 || s.channelAdvertiseID() > 255 || req.Server != byte(s.channelAdvertiseID()) || req.Channel != byte(session.channel.ID) {
		s.logGameEvent(session, "game-current-raid-peer-check-rejected", "type", op, "reason", "request_or_local_context_rejected", "body_len", len(body))
		return s.sendRaidCommandFailure(session, op)
	}
	source, bound := s.currentRaidLocalIdentity(session)
	target, online := s.currentRaidPeerBindingForCheck(session, req.TargetCharKey)
	if !bound || !online || !s.currentRaidInvitationPeers(source, target) {
		s.logGameEvent(session, "game-current-raid-peer-check-rejected", "type", op,
			"reason", "target_session_unresolved", "source_char_id", selectedCharacterID(session),
			"target_id", req.TargetCharKey, "bound", bound, "online", online)
		return s.sendRaidCommandFailure(session, op)
	}
	s.raidMu.Lock()
	targetRaid := s.runtimeRaidByMemberLocked(target.character)
	sourceRaid := s.runtimeRaidByMemberLocked(source.character)
	var key uint32
	var leader uint16
	var members byte
	valid := s.currentRaidInvitationPeers(source, target)
	if targetRaid != nil {
		// This is a read-only menu lookup, not admission. The existing native
		// cache needs the target's real raid even when the requester is solo.
		valid = valid && targetRaid.RaidKey != 0 && targetRaid.LeaderID != 0 &&
			runtimeRaidMemberIndex(*targetRaid, targetRaid.LeaderID) >= 0 &&
			(s.raidPresenceContext(session, *targetRaid, s.accountIDForSession(session)) ||
				s.lateRaidPendingLocked(targetRaid, target, source, time.Now()))
		key, leader = targetRaid.RaidKey, targetRaid.LeaderID
		members = byte(len(targetRaid.Members))
	} else {
		// An unassigned target is inviteable only by an actual recruiting
		// leader. Do not reopen the invite menu for an unassigned requester.
		valid = valid && s.currentRaidInvitationOpenLocked(sourceRaid, source, target)
	}
	s.raidMu.Unlock()
	if !valid {
		s.logGameEvent(session, "game-current-raid-peer-check-rejected", "type", op,
			"reason", "raid_context_not_open", "source_char_id", source.character, "target_id", target.character)
		return s.sendRaidCommandFailure(session, op)
	}
	return s.sendGameUpperRawClassCodec(session, op, raid.BuildCurrentPeerCheckACK(key, leader, members), 1, true)
}

func (s *Service) currentRaidInvitationOpenLocked(state *runtimeRaidState, inviter, recipient boundGameSessionCharacter) bool {
	route, supported := currentRaidRouteForChannel(int(inviter.session.channel.Type))
	return state != nil && state.CurrentLayout && state.LeaderID == inviter.character && !state.Starting && state.CurrentUIFlags[0] == 0 &&
		(!state.Started || s.lateRaidOpenLocked(state, inviter, recipient, time.Now())) &&
		supported && state.RouteOrRaidType == route && byte(state.RaidKey>>16) == byte(inviter.session.channel.ID) && len(state.Members) < currentRaidMemberMaximum(*state) && s.runtimeRaidByMemberLocked(recipient.character) == nil && s.currentRaidInvitationPeers(inviter, recipient)
}

func (s *Service) handleCurrentRaidInvitation(session *gameSession, op uint16, req party.RequestPeerRequest) error {
	if !s.currentRaidSessionAuthorized(session) || req.Value2 != 0 {
		s.logGameEvent(session, "game-current-raid-invitation-rejected", "type", op, "reason", "authentication_or_tail_rejected", "target_id", req.TargetID, "value2", req.Value2)
		return s.sendRaidCommandFailure(session, op)
	}
	inviter, bound := s.currentRaidLocalIdentity(session)
	recipient, online := s.currentRaidPeerBinding(session, req.TargetID)
	if !bound || !online || !s.currentRaidInvitationPeers(inviter, recipient) {
		recipientChannel := -1
		if recipient.session != nil {
			recipientChannel = recipient.session.channel.ID
		}
		s.logGameEvent(session, "game-current-raid-invitation-rejected", "type", op,
			"reason", "recipient_session_unresolved", "inviter_char_id", selectedCharacterID(session),
			"target_id", req.TargetID, "bound", bound, "online", online,
			"target_channel", recipientChannel, "source_channel", session.channel.ID)
		return s.sendRaidCommandFailure(session, op)
	}
	s.raidMu.Lock()
	state := s.runtimeRaidByMemberLocked(inviter.character)
	if !s.currentRaidInvitationOpenLocked(state, inviter, recipient) {
		s.raidMu.Unlock()
		s.logGameEvent(session, "game-current-raid-invitation-rejected", "type", op,
			"reason", "raid_context_not_open", "inviter_char_id", inviter.character, "target_id", recipient.character)
		return s.sendRaidCommandFailure(session, op)
	}
	if s.currentRaidInvitations == nil {
		s.currentRaidInvitations = make(map[uint16]currentRaidInvitation)
	}
	now := time.Now()
	for id, pending := range s.currentRaidInvitations {
		if !pending.expires.After(now) {
			delete(s.currentRaidInvitations, id)
		}
	}
	pending := currentRaidInvitation{raidKey: state.RaidKey, raidOwner: state, inviter: inviter, recipient: recipient, expires: now.Add(2 * time.Minute)}
	if state.Started {
		pending.late = lateRaidWindowFor(state.Battle)
	}
	// Hold the identity directory through capability registration so a
	// concurrent rebind cannot cross the final generation check.
	s.mu.Lock()
	if !s.currentRaidInvitationIdentityLocked(inviter) || !s.currentRaidInvitationIdentityLocked(recipient) {
		s.mu.Unlock()
		s.raidMu.Unlock()
		s.logGameEvent(session, "game-current-raid-invitation-rejected", "type", op,
			"reason", "identity_changed_at_registration", "inviter_char_id", inviter.character, "target_id", recipient.character)
		return s.sendRaidCommandFailure(session, op)
	}
	s.currentRaidInvitations[recipient.character] = pending
	s.mu.Unlock()
	s.raidMu.Unlock()
	if pending.late.instance != "" {
		return s.sendLateRaidInvitation(pending, op, req)
	}
	// Real class0/op7 mode10 consumes source/u8/u32 and three u16 values.
	// The last two u16 values are the sender's verified zero tail, not raid ID.
	if err := s.sendGameUpperRawClassCodec(recipient.session, 7, party.BuildRequestPeerNotice(inviter.character, req), 0, true); err != nil {
		s.raidMu.Lock()
		if s.currentRaidInvitations[recipient.character] == pending {
			delete(s.currentRaidInvitations, recipient.character)
		}
		s.raidMu.Unlock()
		return err
	}
	s.logGameEvent(session, "game-current-raid-invitation-pending", "raid_key", pending.raidKey, "inviter", inviter.character, "recipient", recipient.character)
	return s.sendGameUpperRawClassCodec(session, op, []byte{1}, 1, true)
}

func (s *Service) handleCurrentRaidInvitationAcceptance(session *gameSession, op uint16, req party.ResponsePeerRequest) error {
	// Only the actual observed accepting value0 is admitted. Unknown rejection
	// business values neither join nor consume the pending invitation.
	if !s.currentRaidSessionAuthorized(session) || req.Value != 0 {
		s.logGameEvent(session, "game-current-raid-invitation-acceptance-rejected", "type", op,
			"reason", "authentication_or_value_rejected", "target_id", req.TargetID, "value", req.Value)
		return s.sendRaidCommandFailure(session, op)
	}
	recipient, bound := s.currentRaidLocalIdentity(session)
	inviter, online := s.currentRaidPeerBinding(session, req.TargetID)
	if !bound || !online || !s.currentRaidInvitationPeers(inviter, recipient) {
		s.logGameEvent(session, "game-current-raid-invitation-acceptance-rejected", "type", op,
			"reason", "inviter_session_unresolved", "recipient_char_id", selectedCharacterID(session),
			"target_id", req.TargetID, "bound", bound, "online", online)
		return s.sendRaidCommandFailure(session, op)
	}
	row, available := s.currentRaidApplicantRecord(session, raid.CurrentOtherChannelJoinRequest{})
	if !available {
		s.logGameEvent(session, "game-current-raid-invitation-acceptance-rejected", "type", op,
			"reason", "applicant_record_unavailable", "recipient_char_id", selectedCharacterID(session))
		return s.sendRaidCommandFailure(session, op)
	}
	s.raidMu.Lock()
	pending, found := s.currentRaidInvitations[recipient.character]
	state := s.raids[pending.raidKey]
	if !found || state != pending.raidOwner ||
		pending.inviter != inviter || pending.recipient != recipient ||
		!pending.expires.After(time.Now()) ||
		!s.currentRaidInvitationOpenLocked(state, inviter, recipient) {
		s.raidMu.Unlock()
		s.logGameEvent(session, "game-current-raid-invitation-acceptance-rejected", "type", op,
			"reason", "pending_capability_stale", "recipient_char_id", recipient.character,
			"inviter_char_id", inviter.character, "found", found)
		return s.sendRaidCommandFailure(session, op)
	}
	if state.Started || pending.late.instance != "" {
		if !s.lateRaidPendingLocked(state, inviter, recipient, time.Now()) {
			s.raidMu.Unlock()
			return s.sendRaidCommandFailure(session, op)
		}
		captured := cloneRuntimeRaidState(*state)
		s.raidMu.Unlock()
		return s.acceptLateRaidInvitation(pending, op, row, captured)
	}
	// raidMu protects capacity and membership; mu protects both selected
	// identities through the commit. Lock order is raidMu then mu, matching
	// the existing raid owner generation checks.
	s.mu.Lock()
	if !s.currentRaidInvitationIdentityLocked(inviter) || !s.currentRaidInvitationIdentityLocked(recipient) {
		s.mu.Unlock()
		s.raidMu.Unlock()
		s.logGameEvent(session, "game-current-raid-invitation-acceptance-rejected", "type", op,
			"reason", "identity_changed_at_commit", "recipient_char_id", recipient.character, "inviter_char_id", inviter.character)
		return s.sendRaidCommandFailure(session, op)
	}
	placedMember, placed := s.appendRuntimeRaidMemberWithLegalGroupLocked(state, runtimeRaidMemberState{CharID: row.CharKey, Name: row.Name, Level: uint32(row.Level), Job: row.Job, GrowType: row.Grow, UserState: 1, HPPercent: 100, MPPercent: 100})
	if !placed {
		s.mu.Unlock()
		s.raidMu.Unlock()
		s.logGameEvent(session, "game-current-raid-invitation-acceptance-rejected", "type", op,
			"reason", "member_placement_failed", "recipient_char_id", recipient.character)
		return s.sendRaidCommandFailure(session, op)
	}
	delete(s.currentRaidInvitations, recipient.character)
	s.mu.Unlock()
	snapshot := cloneRuntimeRaidState(*state)
	s.raidMu.Unlock()
	s.logGameEvent(session, "game-current-raid-invitation-accepted", "raid_key", snapshot.RaidKey, "inviter", inviter.character, "recipient", recipient.character, "member_count", len(snapshot.Members), "group_index", placedMember.GroupIndex, "slot_order", placedMember.SlotOrder)
	return s.deliverCurrentRaidJoin(state, snapshot, inviter, recipient, recipient, op, req.TargetID)
}

// Caller holds Service.mu. This predicate is used only while committing the
// invitation capability/member alongside raidMu, not as an unlocked snapshot.
//
// 双传输场景下允许身份落在"同角色的任一活传输"上（与 currentRaidPeerBinding 的
// 解析口径一致），但仍要求角色号、会话代次与连接存活三项全部吻合：旧连接迟到的
// 提交不能借放宽后的判据越过代次校验。
func (s *Service) currentRaidInvitationIdentityLocked(identity boundGameSessionCharacter) bool {
	if identity.session == nil || identity.session.loginRevoked.Load() || identity.character == 0 ||
		identity.session.selectedCharacterID != identity.character ||
		identity.session.characterGeneration != identity.generation {
		return false
	}
	if s.gameSessions[identity.character] == identity.session {
		return true
	}
	return s.liveGameSessions[identity.session.connID] == identity.session && !identity.session.loginRevoked.Load()
}
