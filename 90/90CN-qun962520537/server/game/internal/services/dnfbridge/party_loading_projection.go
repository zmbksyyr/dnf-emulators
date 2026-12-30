package dnfbridge

import (
	"context"
	"strconv"

	"longheng.io/server/internal/modules/dnf/alignedcmd"
	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

// Only the admitted loading callback carries this frozen route. Ordinary town
// and retirement callers retain their canonical-only projection contract.
func (s *Service) sendPartyLoadingRealtimeInfo(session *gameSession, state alignedcmd.PartyState) error {
	plan := session.partyLoadingPrepared
	if plan == nil {
		return s.sendRuntimePartyRealtimeInfoLocal(session, state)
	}
	owner := plan.owner
	membership := s.currentPartyProjectionMembershipGuard(owner.route.canonical, &state)
	current := func() bool { return s.partyDungeonLoadingOwnerCurrent(owner) && membership() }
	_, err := s.sendRetiredPartyPacket(session, 0x0099, runtimePartyRealtimeInfoBody(state), &state, current, false)
	return err
}

func (s *Service) sendPartyLoadingFrameProjection(session *gameSession, state alignedcmd.PartyState, source string) (bool, error) {
	if plan := session.partyLoadingPrepared; plan != nil {
		owner := plan.owner
		return s.sendCurrentPartyRecordProjectionWithLoadingOwner(session, session, state, source, nil,
			currentPartyFrameOwnerSelection{Mode: currentPartyFrameOwnerSession}, 0, &owner, s.partyLoadingRosterBatch(owner, state))
	}
	return s.sendCurrentPartyFrameProjection(session, state, source)
}

// A local op9 still needs the current names, levels and jobs after inventory
// bootstrap. Read them together for this single frame. Missing rows, failed
// batches and replacement bindings retain the ordinary per-member lookup.
func (s *Service) partyLoadingRosterBatch(owner partyDungeonLoadingOwner, state alignedcmd.PartyState) *partyFrameCharacterBatch {
	if state.PartyID <= 0 || !s.partyDungeonLoadingOwnerCurrent(owner) {
		return nil
	}
	repos, ok := s.repositoryGroup()
	if !ok {
		return nil
	}
	if _, ok := repos.Character.(dnfrepo.CharacterMirrorStatsBatchReader); !ok {
		return nil
	}
	members := runtimePartyMembers(state)
	ids := make([]string, 0, len(members))
	identities := make([]boundGameSessionCharacter, 0, len(members))
	for _, member := range members {
		identity := owner.route.canonical
		if member.UserID != identity.character {
			var found bool
			identity, found = s.onlineGameSessionCharacterSnapshot(member.UserID)
			if !found {
				continue
			}
		}
		ids = append(ids, strconv.Itoa(int(identity.character)))
		identities = append(identities, identity)
	}
	if len(ids) < 2 {
		return nil
	}
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	rows, err := dnfrepo.LoadCharacterMirrorStatsBatch(ctx, repos.Character, ids, dnfrepo.CharacterGrowTypeStatKey)
	if err != nil {
		return nil
	}
	batch := newPartyFrameCharacterBatch(s)
	for i, identity := range identities {
		row, ok := rows[ids[i]]
		if !ok {
			continue
		}
		name := row.Name
		if name == "" {
			name = csharpSelectCharacterName(identity.character)
		}
		batch.seedProjectionCharacter(identity, name, dnfrepo.CharacterRecord{
			CharacterID: row.CharacterID, AccountID: row.AccountID, Slot: row.Slot,
			Name: row.Name, Job: row.Job, Level: row.Level, Stats: row.Stats,
			CreatedAt: row.CreatedAt, UpdatedAt: row.UpdatedAt,
		}, true)
	}
	return batch
}
