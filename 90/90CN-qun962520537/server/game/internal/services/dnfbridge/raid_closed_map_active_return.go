package dnfbridge

import (
	"context"

	"longheng.io/server/internal/modules/dnf/worldmap"
)

const currentAntonClosedMapReturnSource = "raid_closed_map_active_return"

// The ordinary party is retained, but the actor, entry and town confirmation
// are per character. No member is acknowledged on behalf of another one.
type currentAntonClosedMapReturn struct {
	identity      boundGameSessionCharacter
	raid          *runtimeRaidState
	battle        *runtimeRaidBattle
	participation currentRaidParticipation
	origin        currentTownPositionSnapshot
}

// Called in the recipient's existing progress event, after any real result.
// The snapshot is only a filter. Revalidate the live owner before and after
// preparing the town transition, and once more on that client's scene request.
func (s *Service) sendCurrentAntonClosedMapReturn(identity boundGameSessionCharacter, aggregate *runtimeRaidState, latest runtimeRaidState) error {
	b, session := latest.Battle, identity.session
	if s.options.currentClientVersion != "official-24.9" || session == nil || aggregate == nil || b == nil || b.Mode != 1 || b.Single || b.TimedOut {
		return nil
	}
	p, found := b.Participation[identity.character]
	if !found || p.Session != session || p.Generation != identity.generation || p.Runtime == nil || p.Phase != b.Phase || p.RunID == "" || p.Attempt != currentRaidAdmissionEpoch(b) || !currentAntonMapClosedForRetreat(b, p.DungeonID) {
		return nil
	}
	if _, cleared := b.ClearedRuns[p.RunID]; cleared {
		return nil
	}
	s.raidMu.Lock()
	live := s.raids[latest.RaidKey]
	if live != aggregate || !live.Started || live.Battle == nil || live.Battle.InstanceID != b.InstanceID || live.Battle.Participation[identity.character] != p {
		s.raidMu.Unlock()
		return nil
	}
	closed := &currentAntonClosedMapReturn{identity: identity, raid: live, battle: live.Battle, participation: p}
	s.raidMu.Unlock()
	r := p.Runtime
	session.dungeon.mu.Lock()
	if session.dungeon.runtime != r || r.raidEntry == nil || r.townReturnOp24Sent || r.raidDeadlineReturn != nil {
		session.dungeon.mu.Unlock()
		return nil
	}
	if r.townReturnPending {
		// A prior write failed before op24. Only retry that exact automatic owner.
		defer session.dungeon.mu.Unlock()
		owner := r.raidTablePartyReturn
		if owner == nil || owner.closed == nil || r.townReturnSource != currentAntonClosedMapReturnSource || !s.currentAntonClosedMapReturnMatches(session, r, owner) {
			return nil
		}
		return s.sendCurrentDungeonReturnToTownLocked(session, r, r.townReturnTransition, 0, currentAntonClosedMapReturnSource)
	}
	closed.origin = r.townReturnOrigin
	owner := &currentRaidTablePartyReturn{instance: r.partyInstance, entry: *r.raidEntry, closed: closed}
	owner.entry.Participants = append([]uint16(nil), r.raidEntry.Participants...)
	if len(owner.entry.Participants) > 0 {
		owner.leader.character = owner.entry.Participants[0]
	}
	valid := s.currentAntonClosedMapReturnMatches(session, r, owner)
	session.dungeon.mu.Unlock()
	if !valid {
		return nil
	}
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	transition, err := s.prepareCurrentDungeonTownTransitionForSession(ctx, session, identity.character)
	cancel()
	if err != nil {
		return err
	}
	session.dungeon.mu.Lock()
	defer session.dungeon.mu.Unlock()
	if session.dungeon.runtime != r || r.townReturnPending || r.townReturnOp24Sent || r.raidDeadlineReturn != nil || !s.currentAntonClosedMapReturnMatches(session, r, owner) {
		return nil
	}
	r.raidTablePartyReturn = owner
	err = s.sendCurrentDungeonReturnToTownLocked(session, r, transition, 0, currentAntonClosedMapReturnSource)
	if !r.townReturnPending {
		r.raidTablePartyReturn = nil
	}
	if r.townReturnOp24Sent {
		s.logGameEvent(session, "game-raid-closed-map-return-sent", "instance_id", b.InstanceID, "run_id", p.RunID, "dungeon_id", p.DungeonID, "char_id", identity.character)
	}
	return err
}

// Caller holds only this recipient's dungeon.mu. An obsolete party or scene
// must never retire a replacement runtime, even for the same character ID.
func (s *Service) currentAntonClosedMapReturnMatches(session *gameSession, r *runtimeDungeonState, owner *currentRaidTablePartyReturn) bool {
	c := owner.closed
	if c == nil || session == nil || session != c.identity.session || session.dungeon.runtime != r || r != c.participation.Runtime || r.Session == nil || r.raidEntry == nil ||
		!s.boundGameSessionCharacterCurrent(c.identity) || session.loginRevoked.Load() || r.partyInstance != owner.instance || r.townReturnOrigin != c.origin ||
		!currentAntonMapReturnOwnerMatches(session, r) || !sameRaidParticipants(owner.entry.Participants, r.raidEntry.Participants) ||
		r.raidEntry.RunID != c.participation.RunID || r.Dungeon.ID != int64(c.participation.DungeonID) ||
		(r.townReturnPending && (r.raidTablePartyReturn != owner || r.townReturnSource != currentAntonClosedMapReturnSource)) {
		return false
	}
	if party, found := s.runtimePartyManagerForService().SnapshotByUser(c.identity.character, c.identity.generation); found {
		if owner.instance == nil || party.ID != instancePartyIDOfPartyDungeonInstance(owner.instance) {
			return false
		}
	} else if owner.instance != nil {
		return false
	}
	if r.Session.Snapshot().Run.Status == worldmap.DungeonRunCompleted {
		// If a legitimate local completion won after op24, only the ordinary
		// completed-result barrier can release it. Never create a clear here.
		return r.townReturnPending && r.townReturnOp24Sent && s.currentRaidCompletedMapTownReturnReady(session, r)
	}
	return s.currentRaidTableActiveReturnFor(session, r, c)
}
