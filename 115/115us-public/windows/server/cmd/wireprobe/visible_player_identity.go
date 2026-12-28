package main

// Copy only immutable identity while holding the hub lock. Never read another
// connection's worldSession, or retain its mutable scene fields across I/O.
type visiblePlayerIdentity struct {
	peer    *lanPeer
	roleID  int64
	context [2]byte
}

func (w *worldSession) visiblePlayerIdentity(actor uint16) (visiblePlayerIdentity, bool) {
	if w == nil || w.hub == nil || w.peer == nil || actor == 0 || actor == 65535 {
		return visiblePlayerIdentity{}, false
	}
	w.hub.mu.Lock()
	defer w.hub.mu.Unlock()
	if _, joined := w.hub.peers[w.peer]; !joined {
		return visiblePlayerIdentity{}, false
	}
	for p := range w.hub.peers {
		if p.robot || p.roleID <= 0 || p.actorID != actor || !visible(w.peer, p) {
			continue
		}
		identity, ok := realPartySceneIdentity(p)
		if !ok {
			return visiblePlayerIdentity{}, false
		}
		return visiblePlayerIdentity{p, p.roleID, identity}, true
	}
	return visiblePlayerIdentity{}, false
}

func (w *worldSession) sameVisiblePlayer(actor uint16, before visiblePlayerIdentity) bool {
	after, ok := w.visiblePlayerIdentity(actor)
	return ok && after == before
}
