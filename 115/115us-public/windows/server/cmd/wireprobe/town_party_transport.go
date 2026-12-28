package main

import "fmt"

// Socket indexes exclude the local player; native seats include it. Keep
// those two namespaces separate, particularly for a member whose peer is
// the captain in native seat zero. The live 20261023 member probes carry
// sender=1, inner seat=1, and that member's actor, in both captain directions.
// All accesses are protected by transport.mu.
func (t *townRobotTransport) wireSlotLocked(peer *townRobotUDP, socketSlot byte) byte {
	if t.partySeats == nil {
		return t.currentSlotLocked(peer, socketSlot)
	}
	if t.currentSlotLocked(peer, socketSlot) == 0 {
		return 255
	}
	if slot, ok := t.partySeats[peer.actor]; ok {
		return slot
	}
	return 255
}

func (t *townRobotTransport) setPartyRoster(actors []uint16) error {
	t.mu.Lock()
	defer t.mu.Unlock()
	if t.closed || !t.openRemote || len(actors) < 2 || len(actors) > 4 || len(actors) != len(t.peers)+1 {
		return fmt.Errorf("invalid real party transport roster")
	}
	seats := make(map[uint16]byte, len(actors))
	for i, actor := range actors {
		if actor == 0 || actor == 65535 {
			return fmt.Errorf("invalid real party actor")
		}
		if _, duplicate := seats[actor]; duplicate {
			return fmt.Errorf("duplicate real party actor")
		}
		seats[actor] = byte(i)
	}
	self, ok := seats[t.ownerActor]
	if !ok {
		return fmt.Errorf("local actor absent from real party")
	}
	for _, peer := range t.peers {
		if slot, ok := seats[peer.actor]; !ok || slot == self {
			return fmt.Errorf("remote actor absent from real party")
		}
	}
	changed := len(seats) != len(t.partySeats)
	for actor, slot := range seats {
		old, ok := t.partySeats[actor]
		changed = changed || !ok || old != slot
	}
	if !changed {
		return nil
	}
	for _, peer := range t.peers {
		old, known := t.partySeats[peer.actor]
		if known && old != seats[peer.actor] {
			t.reseatReliableLocked(peer, old, seats[peer.actor])
		}
		// Adding a member preserves evidence for peers whose seats do not change.
		if !known || old != seats[peer.actor] || t.ownerSlot != self {
			peer.received, peer.reported = 0, 0
		}
	}
	t.partySeats, t.ownerSlot, t.completed = seats, self, false
	return nil
}

// Called under fleet.mu before reserving an instance. A TCP roster or a
// captain's completed handshake is not proof of every member's connection.
func (party *townParty) connectionsReadyLocked() bool {
	for _, member := range party.members {
		t := party.transports[member]
		if t == nil {
			return false
		}
		t.mu.Lock()
		ready := t.ownerActor == member.actorID && t.partySeats[member.actorID] == t.ownerSlot && !t.closed && t.completed && len(t.partySeats) == len(party.members) && len(t.peers) == len(party.members)-1
		for slot, p := range party.members {
			s, ok := t.partySeats[p.actorID]
			ready = ready && ok && int(s) == slot
		}
		for _, peer := range t.peers {
			ready = ready && peer.remote != nil && peer.received&peer.reported&3 != 0
		}
		t.mu.Unlock()
		if !ready {
			return false
		}
	}
	return len(party.members) >= 2
}
