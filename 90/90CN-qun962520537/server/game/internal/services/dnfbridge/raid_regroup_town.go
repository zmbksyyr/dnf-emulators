package dnfbridge

import "longheng.io/server/internal/modules/dnf/party"

// Scope recovery to members of one active Anton/Luke raid. FiendWar owns
// encounter parties separately. Never hold raidMu across a dungeon lock or I/O.
func (s *Service) sameRegroupRaid(a, b boundGameSessionCharacter) bool {
	if a.session == nil || b.session == nil || a.character == b.character || s.partyChannelMismatch(a.session, b.session) {
		return false
	}
	route, ok := currentRaidRouteForChannel(int(a.session.channel.Type))
	if !ok || route > 1 || a.session.channel.Type != b.session.channel.Type {
		return false
	}
	s.raidMu.Lock()
	defer s.raidMu.Unlock()
	state := s.runtimeRaidByMemberLocked(a.character)
	if state == nil || !state.Started || state.Battle == nil || runtimeRaidMemberIndex(*state, b.character) < 0 {
		return false
	}
	battle := state.Battle
	return !battle.Single && battle.FiendWar == nil && battle.Mode == route+1 && battle.ChannelID == a.session.channel.ID && battle.ChannelType == a.session.channel.Type &&
		s.boundGameSessionCharacterCurrent(a) && s.boundGameSessionCharacterCurrent(b)
}

func (s *Service) raidRegroupInTransition(a, b boundGameSessionCharacter) bool {
	return s.sameRegroupRaid(a, b) && (s.sessionHasActiveDungeonRuntime(a.session) || s.sessionHasActiveDungeonRuntime(b.session))
}

func (s *Service) handleRaidRegroupRequest(from, to *gameSession, typ uint16, mode byte, canMeet bool) (bool, error) {
	a, ok := s.boundGameSessionCharacterSnapshot(from)
	if !ok {
		return false, nil
	}
	b, ok := s.boundGameSessionCharacterSnapshot(to)
	if !ok || !s.sameRegroupRaid(a, b) {
		return false, nil
	}
	// Do not let a stale town actor route a prompt into a dungeon, or report
	// the online player as missing while either scene is still changing.
	if !canMeet || s.sessionHasActiveDungeonRuntime(from) || s.sessionHasActiveDungeonRuntime(to) {
		return true, s.sendBoundPeerFrame(a, typ, 1, []byte{0, entryIntoPartyFailureInvalid, mode})
	}
	// A second click on a retained teammate is a local refresh only; never
	// transfer leadership, publish a fresh invitation or restart peer transport.
	roster, ok := s.runtimePartyManagerForService().SnapshotByUser(a.character, a.generation)
	if !ok || b.generation == 0 || beforeMemberGeneration(roster, b.character) != b.generation {
		return false, nil
	}
	if err := s.sendBoundPeerFrame(a, typ, 1, party.BuildRequestPeerAck()); err != nil {
		return true, err
	}
	if !s.boundGameSessionCharacterCurrent(a) || !s.boundGameSessionCharacterCurrent(b) {
		return true, nil
	}
	return true, s.sendRuntimePartySnapshotLocal(from, roster.StateFor(a.character), false, partyPeerEndpointsAfterRosterOff)
}
