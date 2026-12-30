package dnfbridge

import (
	"context"
	"sync/atomic"
	"time"

	"longheng.io/server/internal/modules/dnf/party"
)

// Only the two participants of the silent direction can defer this tick.
// Re-read both visits next time. Never wait for a scene callback from the relay.
func (s *Service) silentPartyReminderReady(incoming, silent *currentPartyUDPRelayLeg) bool {
	for _, binding := range [...]currentPartyUDPRelayBinding{silent.binding, incoming.binding} {
		who, online := s.onlineGameSessionCharacterSnapshot(binding.characterID)
		p := who.session
		if !online || p == nil || who.generation != binding.generation || p.loginRevoked.Load() {
			return false
		}
		epoch := p.dungeon.sceneEpoch.Load()
		if !p.dungeon.mu.TryLock() {
			return false
		}
		runtime := p.dungeon.runtime
		returning := p.confirmedDungeonReturnStatePending || p.selectorReturnPresence != nil ||
			(runtime != nil && runtime.townReturnPending)
		inDungeon := p.dungeon.inDungeon.Load()
		p.dungeon.mu.Unlock()
		if returning || (inDungeon && runtime == nil) {
			return false
		}
		if runtime != nil {
			if _, ready := p.stablePartyRecoveryScene(); !ready {
				return false
			}
		} else {
			// A settled town can legitimately omit the dungeon completion frame.
			if !p.townMu.TryLock() {
				return false
			}
			pending := currentCompletedTownReturnPendingSettlementLocked(p)
			p.townMu.Unlock()
			if pending {
				return false
			}
		}
		if p.dungeon.sceneEpoch.Load() != epoch || !s.boundGameSessionCharacterCurrent(who) {
			return false
		}
	}
	return true
}

// Pin the exact session and visit. The same player can leave and re-enter the
// very same area or dungeon while the watchdog is waiting for a repository.
func (s *Service) silentPartyVisitGuard(binding currentPartyUDPRelayBinding) func() bool {
	identity, online := s.onlineGameSessionCharacterSnapshot(binding.characterID)
	if !online || identity.session == nil || identity.generation != binding.generation {
		return nil
	}
	epoch := identity.session.dungeon.sceneEpoch.Load()
	presence, present := s.onlinePlayers.PlayerForCharacter(identity.character)
	return func() bool {
		if !s.boundGameSessionCharacterCurrent(identity) || identity.session.loginRevoked.Load() || identity.session.dungeon.sceneEpoch.Load() != epoch {
			return false
		}
		now, found := s.onlinePlayers.PlayerForCharacter(identity.character)
		return found == present && now.presenceGeneration == presence.presenceGeneration
	}
}

func (s *Service) kickSilentPartyPair(incoming, silent *currentPartyUDPRelayLeg, attempt uint32) bool {
	if !s.partyUDPRelaySilentPeerKickMode() || incoming == nil || silent == nil || incoming.key.pvp || silent.key.pvp {
		return false
	}
	r, ok := s.partyRelayBackend().(*currentPartyUDPRelay)
	if !ok || !r.silentPairStillLive(incoming, silent) {
		return false
	}
	target, peer := s.silentPartyVisitGuard(silent.binding), s.silentPartyVisitGuard(incoming.binding)
	if target == nil || peer == nil {
		return false
	}
	// An all-peer refresh can restart already connected links. The membership
	// worker owns proven one-way failures and mixed multi-player rosters.
	r.mu.Lock()
	task := silent.townRetry
	r.mu.Unlock()
	current := func() bool {
		if !target() || !peer() || s.partyRelayBackend() != r || !r.silentPairStillLive(incoming, silent) || r.holdTownRetryRoster(silent) {
			return false
		}
		if task == nil {
			return true
		}
		// Even the old zero/one-probe fallback must wait for this visit's
		// town confirmation. A late settlement must not restart formation.
		_, ready := s.townRetryParticipant(task, silent.key.ownerID)
		return ready && s.currentPartyTownRetry(r, task)
	}
	// If an eligible refresh retires during preparation, do not replace it
	// with an ordinary reminder against a different socket or roster.
	if attempt == 2 && silent.regroupFrom != 0 && incoming.regroupFrom == silent.regroupFrom {
		if handled, delivered := s.recoverRegroupSilentPeer(incoming, silent); handled {
			return delivered
		}
	}
	if !current() {
		return false
	}
	return s.kickSilentPartyMemberChecked(silent.key.partyID, silent.key.ownerID, silent.binding.generation, current)
}

// A bidirectional port match is only an eligibility hint. Check the actual
// sockets at delivery: a new party can have identical IDs, ports and slots.
func (r *currentPartyUDPRelay) regroupOneWayCurrent(incoming, silent *currentPartyUDPRelayLeg) bool {
	r.mu.Lock()
	defer r.mu.Unlock()
	if !r.pairCurrentLocked(incoming, silent) || silent.key.pvp || silent.regroupFrom == 0 ||
		incoming.regroupFrom != silent.regroupFrom || incoming.binding != silent.peerBinding || silent.binding != incoming.peerBinding {
		return false
	}
	for key := range r.legs {
		if !key.pvp && key.partyID == silent.key.partyID && key != incoming.key && key != silent.key {
			return false
		}
	}
	incoming.mu.Lock()
	active := incoming.received > 0 && incoming.learnedEndpoint != nil && time.Since(incoming.lastReceivedAt) < silentPeerKickInterval
	incoming.mu.Unlock()
	silent.mu.Lock()
	defer silent.mu.Unlock()
	return active && silent.received == 0 && silent.learnedEndpoint == nil && silent.kicks == 2 && time.Since(silent.createdAt) < partyRelayRegroupWindow
}

// Check both town registrations, not just the raid/channel or character IDs.
// Do not wait on a dungeon or town lock when called from the final wire guard.
func (s *Service) regroupTownActorCurrent(identity boundGameSessionCharacter, presence onlinePlayerInfo, epoch uint64) bool {
	p := identity.session
	if !s.boundGameSessionCharacterCurrent(identity) || p.loginRevoked.Load() || p.dungeon.sceneEpoch.Load() != epoch || p.dungeon.inDungeon.Load() || !p.dungeon.mu.TryLock() {
		return false
	}
	empty := p.dungeon.runtime == nil && !p.confirmedDungeonReturnStatePending && p.selectorReturnPresence == nil
	p.dungeon.mu.Unlock()
	if !empty || !p.townMu.TryLock() {
		return false
	}
	ready := p.townSceneReadyCharacterID == identity.character && !p.townSelectorOriginBound &&
		!currentCompletedTownReturnPendingSettlementLocked(p) && int(currentTownActorOwnerContext(p)) == presence.ChannelID
	p.townMu.Unlock()
	now, ok := s.onlinePlayers.PlayerForCharacter(identity.character)
	return ready && ok && now.Session == p && now.presenceGeneration == presence.presenceGeneration && !now.visualSuppressed
}

// NOTI9 attaches existing actors. A repeated roster alone cannot restore a
// missing peer after a return to town. For the second reminder only, rebuild
// that one actor on the silent recipient before its normal formation frames.
// Never remove an actor, retire a native party, or write to a bystander.
func (s *Service) recoverRegroupSilentPeer(incoming, silent *currentPartyUDPRelayLeg) (handled, delivered bool) {
	if s == nil || !s.partyUDPRelaySilentPeerKickMode() || s.options.currentClientVersion != "official-24.9" ||
		s.onlinePlayers == nil || s.partyFormationOrder() != partyFormationOrderVendorWire || s.partyPeerEndpointIncludeSelf().includesSelf() {
		return false, false
	}
	r, ok := s.partyRelayBackend().(*currentPartyUDPRelay)
	if !ok || !r.regroupOneWayCurrent(incoming, silent) {
		return false, false
	}
	id := silent.key.partyID
	target, online := s.onlineGameSessionCharacterSnapshot(silent.key.ownerID)
	peer, found := s.onlineGameSessionCharacterSnapshot(incoming.key.ownerID)
	if !online || !found || target.generation != silent.binding.generation || peer.generation != incoming.binding.generation {
		return true, false
	}
	if !s.sameRegroupRaid(target, peer) {
		return false, false
	}
	manager := s.runtimePartyManagerForService()
	before, active := manager.SnapshotByUser(target.character, target.generation)
	if !active || before.ID != id || len(before.Members) != 2 || beforeMemberGeneration(before, peer.character) != peer.generation {
		return true, false
	}
	directed := r.holdTownRetryRoster(silent)
	if directed && !r.townRetryWritten(silent, before) {
		return true, false
	}
	receiver, local := s.onlinePlayers.PlayerForCharacter(target.character)
	actor, present := s.onlinePlayers.PlayerForCharacter(peer.character)
	if !local || !present || !s.onlinePlayers.PeerInSameArea(target.character, peer.character) || receiver.Instance == 0 || receiver.RaidBattleInstance == "" ||
		receiver.ChannelID <= 0 || receiver.ChannelID > 255 || receiver.ChannelID != currentClientSelectedChannelID(target.session) {
		return false, false
	}
	if _, _, _, direct := s.partyLANDirectPeerEndpoint(target.session, peer.character); direct {
		return false, false
	}
	targetEpoch, peerEpoch := target.session.dungeon.sceneEpoch.Load(), peer.session.dungeon.sceneEpoch.Load()
	appearance := currentCrossSceneAppearanceRevision(peer.session)
	current := func() bool {
		if !s.regroupTownActorCurrent(target, receiver, targetEpoch) || !s.regroupTownActorCurrent(peer, actor, peerEpoch) ||
			currentCrossSceneAppearanceRevision(peer.session) != appearance || !s.raidMu.TryLock() {
			return false
		}
		raid := s.raids[receiver.Instance]
		same := raid != nil && raid.Started && raid.Battle != nil && raid.Battle.InstanceID == receiver.RaidBattleInstance &&
			receiver.AccountID != "" && actor.AccountID != "" && raid.Battle.MemberAccounts[target.character] == receiver.AccountID &&
			raid.Battle.MemberAccounts[peer.character] == actor.AccountID &&
			runtimeRaidMemberIndex(*raid, target.character) >= 0 && runtimeRaidMemberIndex(*raid, peer.character) >= 0
		s.raidMu.Unlock()
		now, valid := manager.SnapshotByUser(target.character, target.generation)
		return same && valid && sameCurrentPartyProjectionMembership(before, now) && s.partyRelayBackend() == r && r.regroupOneWayCurrent(incoming, silent) &&
			directed == r.holdTownRetryRoster(silent) && (!directed || r.townRetryWritten(silent, before))
	}
	if !current() {
		return false, false
	}
	address, port, exists := r.Endpoint(id, target.character, peer.character)
	if !exists || port != silent.port {
		return false, false
	}
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	// Same-channel rows have no inline profiles. Keep the authoritative
	// leader slot, the recipient's own actor record and the directed port.
	state := before.StateFor(target.character)
	_, name, character, loaded := newPartyFrameCharacterBatch(s).loadCharacter(ctx, target)
	if !loaded || !current() {
		return true, false
	}
	var members []currentSceneOp9PartyMemberProjection
	for _, m := range runtimePartyMembers(state) {
		members = append(members, currentSceneOp9PartyMemberProjection{State: m})
	}
	owner := byte(receiver.ChannelID)
	roster := buildCurrentSceneOp9ActorPartyDisplayBodyForProfile(currentSceneActorObjectKey(target.character), character, true, name,
		owner, receiver.ChannelID, members, currentSceneOp9PartyLeaderSlot(members, state.UserID), true, s.currentSceneActorRoute())
	endpoints := s.buildPartyPeerEndpointInfoBody([]party.PeerEndpoint{{UserID: peer.character, IPv4: address, Port: port, AccountID: uint32(peer.character)}})
	// Prepare all bodies before the write. No actor inspection, equipment
	// popup, other player's socket, or extra endpoint retry is involved.
	var sent atomic.Bool
	err := s.sendTownRemoteActorStateWithInstall(target.session, actor, "party_regroup_silent_peer", false, nil, nil, func(mode0, mode1 []byte) error {
		if ctx.Err() != nil || !current() {
			return nil
		}
		return s.callGameSession(ctx, target.session, "party-regroup-silent-peer", func() error {
			if ctx.Err() != nil || !current() {
				return nil
			}
			return s.withGameWire(target.session, func() error {
				if ctx.Err() != nil || target.session.channelSceneBatch != nil || !current() {
					return nil
				}
				latest, ok := manager.SnapshotByUser(target.character, target.generation)
				if !ok || !sameCurrentPartyProjectionMembership(before, latest) {
					return nil
				}
				type frame struct {
					id   uint16
					body []byte
				}
				frames := []frame{{2, mode0}, {2, mode1}, {11, endpoints}, {9, roster}, {153, runtimePartyRealtimeInfoBody(latest.StateFor(target.character))}}
				if directed {
					// The first round already sent the only endpoint. Retain the
					// actor, roster and realtime repair without restarting UDP.
					frames = []frame{frames[0], frames[1], frames[3], frames[4]}
				} else if s.partyPeerEndpointsAfterRoster().repeats() {
					frames = append(frames, frame{11, endpoints})
				}
				for i, f := range frames {
					// Finish mode0 + mode1 together. If a genuine reply arrives
					// mid-write, do not restart that working link with a late op11.
					if i >= 2 && (ctx.Err() != nil || !current()) {
						return nil
					}
					outcome, err := s.sendGameUpperRawClassCodecLockedWithOutcome(target.session, f.id, f.body, 0, true)
					if err != nil || outcome != upperPacketWritten {
						return err
					}
				}
				sent.Store(true)
				return nil
			})
		})
	})
	delivered = err == nil && sent.Load()
	s.logGameEvent(target.session, "game-party-regroup-silent-peer-rebind", "party_id", id, "member_id", target.character, "peer_id", peer.character,
		"attempt", 2, "sent", delivered, "error", err, "scope", "one_town_actor_in_existing_reminder_udp_requires_real_return_traffic")
	return true, delivered
}
