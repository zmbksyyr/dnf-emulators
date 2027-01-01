package dnfbridge

import (
	"context"
	"time"

	"longheng.io/server/internal/modules/dnf/party"
)

const partyTownRetryMinDatagrams = 3

// Exactly one worker per committed membership, even when each member is
// sent two copies of op11. Sync may retain old sockets after a third member
// leaves. An old socket's watchdog budget is not a membership identifier.
type partyTownRetry struct {
	roster        party.RuntimePartySnapshot
	channel, kind int
}

func (s *Service) armPartyTownRetry(r *currentPartyUDPRelay, snap party.RuntimePartySnapshot) {
	if !s.partyUDPRelaySilentPeerKickMode() || !r.probeReplay || r.onSilentPair == nil || s.onlinePlayers == nil ||
		s.options.currentClientVersion != "official-24.9" || s.partyPeerEndpointIncludeSelf().includesSelf() || len(snap.Members) < 2 || len(snap.Members) > currentPartyUDPRelayMaxMembers {
		return
	}
	leader, ok := s.onlineGameSessionCharacterSnapshot(snap.Leader)
	if !ok || leader.session == nil || leader.generation != beforeMemberGeneration(snap, snap.Leader) {
		return
	}
	channel, kind := currentClientSelectedChannelID(leader.session), int(leader.session.channel.Type)
	if route, raid := currentRaidRouteForChannel(kind); channel <= 0 || channel > currentOwnerChannelByteLimit || isPVPChannel(leader.session.channel) || leader.session.channel.Type == currentTagTournamentChannelType || (raid && route > 1) {
		return
	}
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.closed || r.done == nil {
		return
	}
	var legs []*currentPartyUDPRelayLeg
	var prior *partyTownRetry
	same := true
	for _, a := range snap.Members {
		for _, b := range snap.Members {
			if a.UserID == b.UserID {
				continue
			}
			l := r.legs[currentPartyUDPRelayLegKey{partyID: snap.ID, ownerID: a.UserID, peerID: b.UserID}]
			if l == nil || l.binding.generation != a.SessionGeneration || l.peerBinding.generation != b.SessionGeneration {
				return
			}
			if len(legs) == 0 {
				prior = l.townRetry
			}
			same = same && l.townRetry == prior
			legs = append(legs, l)
		}
	}
	if same && prior != nil && sameCurrentPartyProjectionMembership(prior.roster, snap) {
		return
	}
	task := &partyTownRetry{snap, channel, kind}
	for _, l := range legs {
		l.townRetry = task
	}
	r.wg.Add(1)
	go s.watchPartyTownRetry(r, r.done, task)
}

// Preserve the existing no-first-packet recovery, and the single-probe
// two-player actor repair. Never restart a connected peer as a side effect
// of another direction's watchdog (including the third reminder).
func (r *currentPartyUDPRelay) holdTownRetryRoster(silent *currentPartyUDPRelayLeg) bool {
	r.mu.Lock()
	defer r.mu.Unlock()
	t := silent.townRetry
	if t == nil {
		return false
	}
	for _, m := range t.roster.Members {
		if m.UserID == silent.key.ownerID {
			continue
		}
		k := currentPartyUDPRelayLegKey{partyID: t.roster.ID, ownerID: silent.key.ownerID, peerID: m.UserID}
		out := r.legs[k]
		k.ownerID, k.peerID = k.peerID, k.ownerID
		in := r.legs[k]
		if out == nil || in == nil || out.townRetry != t || in.townRetry != t || out.receivedDatagramCount() != 0 {
			return true
		}
		packets := in.receivedDatagramCount()
		if packets > 1 || (packets > 0 && len(t.roster.Members) > 2) {
			return true
		}
	}
	return false
}

// Bind a supplemental two-player actor repair to the membership that really
// received the directed endpoint. This never consumes a second op11.
func (r *currentPartyUDPRelay) townRetryWritten(l *currentPartyUDPRelayLeg, roster party.RuntimePartySnapshot) bool {
	r.mu.Lock()
	defer r.mu.Unlock()
	return r.legs[l.key] == l && l.townRetrySent != nil && l.townRetrySent == l.townRetry && sameCurrentPartyProjectionMembership(l.townRetrySent.roster, roster)
}

func (s *Service) watchPartyTownRetry(r *currentPartyUDPRelay, stop <-chan struct{}, task *partyTownRetry) {
	defer r.wg.Done()
	start := time.Now()
	timer := time.NewTimer(r.kickTiming.minAge)
	defer timer.Stop()
	for round := 1; round <= 2; round++ {
		select {
		case <-stop:
			return
		case <-timer.C:
		}
		if !s.currentPartyTownRetry(r, task) {
			return
		}
		for _, m := range task.roster.Members {
			s.retryTownPartyReceiver(r, task, m.UserID, round)
		}
		if round == 1 {
			timer.Reset(time.Until(start.Add(r.kickTiming.minAge + r.kickTiming.interval)))
		}
	}
}

func (s *Service) currentPartyTownRetry(r *currentPartyUDPRelay, t *partyTownRetry) bool {
	if !s.partyUDPRelaySilentPeerKickMode() || s.partyRelayBackend() != r {
		return false
	}
	now, ok := s.runtimePartyManagerForService().SnapshotByID(t.roster.ID)
	if !ok || !sameCurrentPartyProjectionMembership(t.roster, now) {
		return false
	}
	for _, m := range t.roster.Members {
		who, ok := s.onlineGameSessionCharacterSnapshot(m.UserID)
		if !ok || who.generation != m.SessionGeneration || who.session == nil || who.session.loginRevoked.Load() ||
			currentClientSelectedChannelID(who.session) != t.channel || int(who.session.channel.Type) != t.kind || isPVPChannel(who.session.channel) {
			return false
		}
	}
	return true
}

// The pending queue belongs to the silent recipient, not the sender. A
// lifetime receive count alone cannot prove three unexpired held packets.
func (r *currentPartyUDPRelay) townRetryEligible(t *partyTownRetry, owner, peer uint16) *currentPartyUDPRelayLeg {
	r.mu.Lock()
	defer r.mu.Unlock()
	k := currentPartyUDPRelayLegKey{partyID: t.roster.ID, ownerID: owner, peerID: peer}
	silent := r.legs[k]
	k.ownerID, k.peerID = peer, owner
	in := r.legs[k]
	if !r.pairCurrentLocked(in, silent) || in.townRetry != t || silent.townRetry != t || in.binding != silent.peerBinding || in.peerBinding != silent.binding ||
		(silent.townRetrySent != nil && sameCurrentPartyProjectionMembership(silent.townRetrySent.roster, t.roster)) || in.receivedDatagramCount() < partyTownRetryMinDatagrams {
		return nil
	}
	silent.mu.Lock()
	defer silent.mu.Unlock()
	window := silent.pendingWindow
	if window <= 0 {
		window = pendingTTL
	}
	if silent.received != 0 || silent.learnedEndpoint != nil || len(silent.pending.payloads) < partyTownRetryMinDatagrams || silent.pending.since.IsZero() || time.Since(silent.pending.since) > window {
		return nil
	}
	return silent
}

type partyTownParticipant struct {
	who      boundGameSessionCharacter
	presence onlinePlayerInfo
	epoch    uint64
}

func (s *Service) townRetryParticipant(t *partyTownRetry, id uint16) (partyTownParticipant, bool) {
	who, ok := s.onlineGameSessionCharacterSnapshot(id)
	if !ok || who.session == nil || who.generation != beforeMemberGeneration(t.roster, id) {
		return partyTownParticipant{}, false
	}
	info, found := s.onlinePlayers.PlayerForCharacter(id)
	a := partyTownParticipant{who, info, who.session.dungeon.sceneEpoch.Load()}
	return a, found && info.ChannelID == t.channel && info.AccountID != "" && info.AccountID == who.session.accountID && s.regroupTownActorCurrent(who, info, a.epoch)
}

func (s *Service) townRetryPairCurrent(t *partyTownRetry, a, b partyTownParticipant) bool {
	if !s.regroupTownActorCurrent(a.who, a.presence, a.epoch) || !s.regroupTownActorCurrent(b.who, b.presence, b.epoch) {
		return false
	}
	route, raid := currentRaidRouteForChannel(t.kind)
	x, y := a.presence, b.presence
	if !raid {
		return x.RaidBattleInstance == "" && y.RaidBattleInstance == ""
	}
	if route > 1 || x.Instance == 0 || x.Instance != y.Instance || x.RaidBattleInstance == "" || x.RaidBattleInstance != y.RaidBattleInstance || !s.raidMu.TryLock() {
		return false
	}
	defer s.raidMu.Unlock()
	state := s.raids[x.Instance]
	if state == nil || state.RaidKey != x.Instance || !state.Started || state.Battle == nil || state.Battle.TimedOut {
		return false
	}
	battle := state.Battle
	return !battle.Single && battle.FiendWar == nil && battle.Mode == route+1 && battle.ChannelID == t.channel && int(battle.ChannelType) == t.kind && battle.InstanceID == x.RaidBattleInstance &&
		battle.MemberAccounts[x.CharacterID] == x.AccountID && battle.MemberAccounts[y.CharacterID] == y.AccountID && runtimeRaidMemberIndex(*state, x.CharacterID) >= 0 && runtimeRaidMemberIndex(*state, y.CharacterID) >= 0
}

func (s *Service) retryTownPartyReceiver(r *currentPartyUDPRelay, t *partyTownRetry, id uint16, round int) {
	type candidate struct {
		actor partyTownParticipant
		leg   *currentPartyUDPRelayLeg
		row   party.PeerEndpoint
	}
	var candidates []candidate
	for _, m := range t.roster.Members {
		peer := m.UserID
		if peer == id {
			continue
		}
		leg := r.townRetryEligible(t, id, peer)
		if leg == nil {
			continue
		}
		actor, online := s.townRetryParticipant(t, peer)
		address, port, ok := r.Endpoint(t.roster.ID, id, peer)
		if online && ok && port != 0 {
			candidates = append(candidates, candidate{actor, leg, party.PeerEndpoint{UserID: peer, IPv4: address, Port: port, AccountID: uint32(peer)}})
		}
	}
	if len(candidates) == 0 {
		return
	}
	target, ok := s.townRetryParticipant(t, id)
	if !ok {
		return
	}
	p := target.who.session
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	err := s.callGameSession(ctx, p, "party-town-retry", func() error {
		if ctx.Err() != nil {
			return nil
		}
		return s.withGameWire(p, func() error {
			if ctx.Err() != nil || p.channelSceneBatch != nil || !s.currentPartyTownRetry(r, t) {
				return nil
			}
			var rows []party.PeerEndpoint
			var sent []*currentPartyUDPRelayLeg
			for _, c := range candidates {
				if !s.townRetryPairCurrent(t, target, c.actor) {
					continue
				}
				peer := c.row.UserID
				if _, _, _, direct := s.partyLANDirectPeerEndpoint(p, peer); direct {
					continue
				}
				address, port, ok := r.Endpoint(t.roster.ID, id, peer)
				if !ok || address != c.row.IPv4 || port != c.row.Port || r.townRetryEligible(t, id, peer) != c.leg {
					continue
				}
				rows = append(rows, c.row)
				sent = append(sent, c.leg)
			}
			if len(rows) == 0 || ctx.Err() != nil || !s.currentPartyTownRetry(r, t) {
				return nil
			}
			body := s.buildPartyPeerEndpointInfoBody(rows)
			outcome, err := s.sendGameUpperRawClassCodecLockedWithOutcome(p, 11, body, 0, true)
			if err != nil || outcome != upperPacketWritten {
				return err
			}
			r.mu.Lock()
			for _, l := range sent {
				if r.legs[l.key] == l && l.townRetry == t {
					l.townRetrySent = t
				}
			}
			r.mu.Unlock()
			for _, row := range rows {
				s.logGameEvent(p, "party_silent_peer_retry", "party_id", t.roster.ID, "member_id", id, "peer_id", row.UserID, "round", round, "membership_revision", t.roster.MembershipRevision, "op11_written", true)
			}
			return nil
		})
	})
	if err != nil {
		s.logGameEvent(p, "party_silent_peer_retry_failed", "party_id", t.roster.ID, "member_id", id, "round", round, "error", err)
	}
}
