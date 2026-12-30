package dnfbridge

import (
	"context"
	"errors"
	"io"
	"net"
	"sort"
	"time"

	"longheng.io/server/internal/modules/dnf/party"
)

const (
	crossSceneProfileBatchPerMemberBudget = 500 * time.Millisecond
	crossSceneProfileBatchMaxTimeout      = 15 * time.Second
)

// Scale multi-member cross-scene refresh budgets with roster size while keeping
// per-actor repository loads and per-viewer socket writes bounded by
// createWriteTimeout. A 16-20 member raid must not starve later recipients
// under one shared 3-second deadline.
func crossSceneProfileBatchTimeout(memberCount int) time.Duration {
	if memberCount <= 1 {
		return createWriteTimeout
	}
	timeout := createWriteTimeout + time.Duration(memberCount)*crossSceneProfileBatchPerMemberBudget
	if timeout > crossSceneProfileBatchMaxTimeout {
		return crossSceneProfileBatchMaxTimeout
	}
	return timeout
}

// Profile priming supplements the established roster/transport sequence. A
// failed cosmetic projection must not undo committed membership or disconnect
// the actor whose wear operation already succeeded. The next roster or wear
// refresh gets a new batch and retries; failures remain visible in normal logs.
func (s *Service) sendCurrentCrossSceneProfileRefresh(batch *currentCrossSceneProfileBatch, viewer, actor *gameSession, owner byte, reason string) bool {
	delivered, err := batch.sendTracked(viewer, actor, owner)
	if err != nil {
		s.logGameEvent(viewer, "game-peer-userinfo-profile-refresh-failed",
			"source_char_id", selectedCharacterID(viewer), "target_char_id", selectedCharacterID(actor),
			"owner_context", owner, "reason", reason, "error_kind", currentCrossSceneProfileErrorKind(err))
	}
	return delivered
}

// Keep normal logs actionable without copying database or transport errors,
// which can contain addresses, account identifiers or payload fragments.
func currentCrossSceneProfileErrorKind(err error) string {
	switch {
	case errors.Is(err, context.Canceled):
		return "cancelled"
	case errors.Is(err, context.DeadlineExceeded):
		return "deadline"
	case errors.Is(err, io.ErrClosedPipe), errors.Is(err, net.ErrClosed):
		return "connection_closed"
	default:
		return "prepare_or_write"
	}
}

func (s *Service) sendCurrentPartyCrossSceneProfiles(snapshot party.RuntimePartySnapshot) {
	s.sendCurrentPartyCrossSceneProfilesForReceiver(snapshot, nil)
}

func (s *Service) sendCurrentPartyCrossSceneProfilesForReceiver(snapshot party.RuntimePartySnapshot, only *gameSession) {
	if s.options.currentClientVersion != "official-24.9" || len(snapshot.Members) < 2 {
		return
	}
	ctx, cancel := context.WithTimeout(context.Background(), crossSceneProfileBatchTimeout(len(snapshot.Members)))
	defer cancel()
	batch := newCurrentCrossSceneProfileBatch(s, ctx)
	for _, member := range snapshot.Members {
		viewer, ok := s.onlineGameSessionCharacterSnapshot(member.UserID)
		if !ok || viewer.generation != member.SessionGeneration {
			continue
		}
		if (only != nil && viewer.session != only) || !allowAutomaticPeerProfile(viewer.session) {
			continue
		}
		for _, peer := range snapshot.Members {
			actor, ok := s.onlineGameSessionCharacterSnapshot(peer.UserID)
			if !ok || actor.generation != peer.SessionGeneration || actor.character == viewer.character {
				continue
			}
			s.sendCurrentCrossSceneProfileRefresh(batch, viewer.session, actor.session,
				currentConnectionTownActorOwnerContext(viewer.session), "party_roster")
		}
	}
}

// USERINFO mode8 includes a mode3 inspection record. The 90 raid UI can
// display it on a passive update, even after the player closed the window.
// This policy is only for background updates, never a GET_USERINFO reply.
func allowAutomaticPeerProfile(p *gameSession) bool {
	if p == nil {
		return false
	}
	_, raidChannel := currentRaidRouteForChannel(int(p.channel.Type))
	return !raidChannel
}

func (s *Service) broadcastCurrentCrossSceneAppearance(actor *gameSession) {
	if s == nil || s.options.currentClientVersion != "official-24.9" || !allowAutomaticPeerProfile(actor) {
		return
	}
	identity, ok := s.boundGameSessionCharacterSnapshot(actor)
	if !ok {
		return
	}
	ids := make(map[uint16]bool)
	if snapshot, found := s.runtimePartyManagerForService().SnapshotByUser(identity.character, 0); found {
		for _, member := range snapshot.Members {
			ids[member.UserID] = true
		}
	}
	delete(ids, identity.character)
	ordered := make([]int, 0, len(ids))
	for id := range ids {
		ordered = append(ordered, int(id))
	}
	sort.Ints(ordered)
	ctx, cancel := context.WithTimeout(context.Background(), crossSceneProfileBatchTimeout(len(ordered)+1))
	defer cancel()
	defer s.broadcastCurrentInspectedProfile(ctx, actor)
	batch := newCurrentCrossSceneProfileBatch(s, ctx)
	for _, id := range ordered {
		if !s.boundGameSessionCharacterCurrent(identity) {
			return
		}
		viewer, ok := s.onlineGameSession(uint16(id))
		if ok {
			s.sendCurrentCrossSceneProfileRefresh(batch, viewer, actor,
				currentConnectionTownActorOwnerContext(viewer), "equipment_appearance")
		}
	}
}
