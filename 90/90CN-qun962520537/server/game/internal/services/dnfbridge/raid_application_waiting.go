package dnfbridge

import "sync/atomic"

// An authenticated leader can operate the waiting-room UI on a second game
// connection. Record only its routing identity, without retaining a detached
// gameSession in the raid. A room recreated with the same key gets no hint.
type raidApplicationSocket struct {
	connID     string
	generation uint64
}

type raidApplicationWaitingUI struct {
	character   uint16
	account     string
	channelID   int
	channelType byte
	sender      raidApplicationSocket
	resident    raidApplicationSocket
	replaced    atomic.Bool
}

func raidApplicationTransportStopped(p *gameSession) bool {
	return p == nil || (p.ctx != nil && p.ctx.Err() != nil) || p.gameTransportContext().Err() != nil
}

// Called with raidMu after the normal 667 authentication and route checks.
// This hint is solely a notification destination. It never confers membership.
func (s *Service) noteRaidApplicationWaitingLocked(state *runtimeRaidState, id boundGameSessionCharacter, waiting bool) {
	p := id.session
	if state.LeaderID != id.character || !s.currentRaidInfoContextVisible(p, *state) || raidApplicationTransportStopped(p) {
		return
	}
	info, _ := s.onlinePlayers.PlayerForCharacter(id.character)
	s.mu.Lock()
	defer s.mu.Unlock()
	if !s.currentRaidInvitationIdentityLocked(id) || !p.loginPacketSeen || !p.accountFromToken || p.accountID == "" {
		return
	}
	sender := raidApplicationSocket{p.connID, id.generation}
	var resident raidApplicationSocket
	if r := info.Session; r != nil {
		resident = raidApplicationSocket{r.connID, r.characterGeneration}
	}
	if old := state.applicationUI; old != nil {
		if waiting && old.character == id.character && old.account == p.accountID && old.sender == sender && old.resident == resident {
			return
		}
		old.replaced.Store(true)
		state.applicationUI = nil
	}
	if waiting {
		state.applicationUI = &raidApplicationWaitingUI{
			character: id.character, account: p.accountID, channelID: p.channel.ID,
			channelType: p.channel.Type, sender: sender, resident: resident,
		}
	}
}

// No raid lock or repository IO here. This also runs between the two frames
// under wireMu. A new live resident supersedes an earlier waiting-room hint.
func (s *Service) raidApplicationWaitingBinding(ui *raidApplicationWaitingUI) (boundGameSessionCharacter, bool) {
	if ui == nil || ui.replaced.Load() {
		return boundGameSessionCharacter{}, false
	}
	info, _ := s.onlinePlayers.PlayerForCharacter(ui.character)
	s.mu.Lock()
	defer s.mu.Unlock()
	p := s.gameSessions[ui.character]
	if p == nil || p.connID != ui.sender.connID {
		p = s.liveGameSessions[ui.sender.connID]
	}
	id := boundGameSessionCharacter{session: p, character: ui.character, generation: ui.sender.generation}
	if !s.currentRaidInvitationIdentityLocked(id) || !p.loginPacketSeen || !p.accountFromToken || p.accountID != ui.account ||
		p.channel.ID != ui.channelID || p.channel.Type != ui.channelType || raidApplicationTransportStopped(p) || ui.replaced.Load() {
		return boundGameSessionCharacter{}, false
	}
	if r := info.Session; r != nil && !r.loginRevoked.Load() && !raidApplicationTransportStopped(r) {
		if (info.ChannelID != 0 && info.ChannelID != ui.channelID) || (info.AccountID != "" && info.AccountID != ui.account) ||
			(r != p && (r.connID != ui.resident.connID || r.characterGeneration != ui.resident.generation || r.accountID != ui.account)) {
			return boundGameSessionCharacter{}, false
		}
	}
	return id, true
}

func (s *Service) raidApplicationLeaderBinding(source *gameSession, target uint16) (boundGameSessionCharacter, *raidApplicationWaitingUI, bool) {
	var ui *raidApplicationWaitingUI
	s.raidMu.Lock()
	if state := s.runtimeRaidByMemberLocked(target); state != nil && state.LeaderID == target {
		ui = state.applicationUI
	}
	s.raidMu.Unlock()
	if id, ok := s.raidApplicationWaitingBinding(ui); ok && id.character == target && ui.channelID == source.channel.ID && ui.channelType == source.channel.Type {
		return id, ui, s.currentRaidSessionAuthorized(id.session)
	}

	id, ok := s.currentRaidPeerBinding(source, target)
	if ok && raidApplicationTransportStopped(id.session) {
		// A cancelled UI can remain indexed until the town departure finishes.
		// Only the current authenticated directory owner may replace it here.
		owner, found := s.onlineGameSessionCharacterSnapshot(target)
		if !found || owner.session == id.session || owner.session.accountID != id.session.accountID ||
			owner.session.channel.ID != source.channel.ID || owner.session.channel.Type != source.channel.Type ||
			raidApplicationTransportStopped(owner.session) || !s.currentRaidSessionAuthorized(owner.session) {
			return boundGameSessionCharacter{}, nil, false
		}
		id = owner
	}
	return id, nil, ok && s.raidApplicationEndpointCurrent(id)
}

func (s *Service) raidApplicationLeaderCurrent(p currentRaidApplication) bool {
	if p.waitingUI == nil {
		return s.raidApplicationEndpointCurrent(p.leader)
	}
	id, ok := s.raidApplicationWaitingBinding(p.waitingUI)
	return ok && id == p.leader
}

// Carry the confirmed leader connection through the post-approval refresh.
// Leave the applicant, search, invitation and other raid endpoints unchanged.
func (s *Service) raidJoinApplicationEndpointCurrent(id boundGameSessionCharacter, state runtimeRaidState) bool {
	if s.raidApplicationEndpointCurrent(id) {
		return true
	}
	if id.character != state.LeaderID {
		return false
	}
	active, ok := s.raidApplicationWaitingBinding(state.applicationUI)
	return ok && active == id
}
