package dnfbridge

import "context"

// Only a successful explicit mode8 + mode3 pair primes this actor on the
// viewer's connection. Recheck that pair across the repository reads and
// never turn an automatic roster refresh into an inspection grant.
func (s *Service) currentPeerBuffProfileAllowed(ctx context.Context, v, a boundGameSessionCharacter) bool {
	if v.session == nil || a.session == nil || ctx.Err() != nil {
		return false
	}
	s.mu.Lock()
	sub := v.session.peerProfileSubscription
	s.mu.Unlock()
	if !sub.crossScene || sub.viewer != v || sub.actor != a || sub.owner == 0 || sub.channel == 0 ||
		sub.viewerAccount == "" || sub.actorAccount == "" || v.session.loginRevoked.Load() || a.session.loginRevoked.Load() ||
		!s.currentCrossSceneProfileAllowed(ctx, v.session, a.session, v.character, a.character) {
		return false
	}
	s.mu.Lock()
	current := v.session.peerProfileSubscription == sub
	s.mu.Unlock()
	return current && ctx.Err() == nil && !v.session.loginRevoked.Load() && !a.session.loginRevoked.Load() &&
		s.boundGameSessionCharacterCurrent(v) && s.boundGameSessionCharacterCurrent(a) &&
		sub.channel == currentTownPresenceChannelID(v.session) && sub.channel == currentTownPresenceChannelID(a.session) &&
		sub.viewerAccount == v.session.accountID && sub.actorAccount == a.session.accountID &&
		sub.route == s.currentSceneActorRoute() && sub.owner == currentConnectionTownActorOwnerContext(v.session)
}
