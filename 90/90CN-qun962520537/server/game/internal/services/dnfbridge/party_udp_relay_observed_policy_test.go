package dnfbridge

import (
	"net"
	"testing"
	"time"
)

func TestObservedEndpointCandidatesRequireFreshUnambiguousPort(t *testing.T) {
	address := [4]byte{127, 0, 0, 1}
	leg := &currentPartyUDPRelayLeg{
		key:     currentPartyUDPRelayLegKey{partyID: 9, ownerID: 20, peerID: 10},
		binding: currentPartyUDPRelayBinding{characterID: 20, address: address},
		port:    31020,
	}
	now := time.Now()
	makeRelay := func(entries ...currentPartyUDPRelayObservedProbeEndpoint) *currentPartyUDPRelay {
		return &currentPartyUDPRelay{
			observedEndpointFanout: true,
			memoTTL:                30 * time.Second,
			observedEndpoints:      entries,
		}
	}
	fresh := currentPartyUDPRelayObservedProbeEndpoint{address: address, port: 46020, hitPort: 30001, seenAt: now}

	if got := makeRelay(fresh).unlearnedCandidateTargets(false, leg, nil); len(got) != 1 || got[0].kind != "observed_probe_endpoint" || got[0].target.Port != int(fresh.port) {
		t.Fatalf("fresh unique observed endpoint candidates = %+v", got)
	}
	stale := fresh
	stale.seenAt = now.Add(-31 * time.Second)
	if got := makeRelay(stale).unlearnedCandidateTargets(false, leg, nil); len(got) != 0 {
		t.Fatalf("stale observed endpoint remains a candidate: %+v", got)
	}
	second := fresh
	second.port++
	second.hitPort++
	if got := makeRelay(fresh, second).unlearnedCandidateTargets(false, leg, nil); len(got) != 0 {
		t.Fatalf("ambiguous observed endpoint ports remain candidates: %+v", got)
	}
}

func TestProbeReplayFlushesWhenReverseEndpointWasLearnedBeforeQueue(t *testing.T) {
	loopback := net.IPv4(127, 0, 0, 1)
	receiver, err := net.ListenUDP("udp", &net.UDPAddr{IP: loopback})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = receiver.Close() })
	legSocket, err := net.ListenUDP("udp", &net.UDPAddr{IP: loopback})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = legSocket.Close() })
	oppositeSocket, err := net.ListenUDP("udp", &net.UDPAddr{IP: loopback})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = oppositeSocket.Close() })

	key := currentPartyUDPRelayLegKey{partyID: 11, ownerID: 20, peerID: 10}
	reverse := currentPartyUDPRelayLegKey{partyID: 11, ownerID: 10, peerID: 20}
	leg := &currentPartyUDPRelayLeg{key: key, conn: legSocket, port: uint16(legSocket.LocalAddr().(*net.UDPAddr).Port)}
	opposite := &currentPartyUDPRelayLeg{
		key:             reverse,
		conn:            oppositeSocket,
		port:            uint16(oppositeSocket.LocalAddr().(*net.UDPAddr).Port),
		learnedEndpoint: cloneCurrentPartyUDPRelayAddr(receiver.LocalAddr().(*net.UDPAddr)),
	}
	relay := &currentPartyUDPRelay{
		probeReplay: true,
		legs:        map[currentPartyUDPRelayLegKey]*currentPartyUDPRelayLeg{key: leg, reverse: opposite},
	}
	payload := []byte{0x11, 0x22, 0x33, 0x44}
	if !relay.handleUnlearnedProbe(leg, opposite, &net.UDPAddr{IP: loopback, Port: 45010}, payload) {
		t.Fatal("first packet was queued but not flushed to the already learned reverse endpoint")
	}
	if err := receiver.SetReadDeadline(time.Now().Add(time.Second)); err != nil {
		t.Fatal(err)
	}
	buffer := make([]byte, 64)
	n, _, err := receiver.ReadFromUDP(buffer)
	if err != nil {
		t.Fatal(err)
	}
	if string(buffer[:n]) != string(payload) {
		t.Fatalf("flushed payload = %v, want %v", buffer[:n], payload)
	}
	if pending := opposite.peekPendingProbes(); len(pending) != 0 {
		t.Fatalf("flushed packet remained queued: %d", len(pending))
	}
}
