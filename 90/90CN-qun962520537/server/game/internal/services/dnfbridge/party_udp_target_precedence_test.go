package dnfbridge

import (
	"net"
	"testing"
	"time"
)

func TestObservedRelayPrefersSameVisitAndNeverEchoes(t *testing.T) {
	addr := [4]byte{127, 0, 0, 1}
	l := &currentPartyUDPRelayLeg{key: currentPartyUDPRelayLegKey{partyID: 3, ownerID: 8, peerID: 4}, binding: currentPartyUDPRelayBinding{characterID: 8, generation: 2, address: addr}, port: 31001}
	now := time.Now()
	r := &currentPartyUDPRelay{observedEndpointFanout: true, memoTTL: 30 * time.Second, endpointMemo: map[uint16]currentPartyUDPRelayEndpointMemo{8: {partyID: 3, generation: 2, address: addr, valid: true, port: 45001, seenAt: now}}, observedEndpoints: []currentPartyUDPRelayObservedProbeEndpoint{{address: addr, port: 45002, seenAt: now, hitPort: 30001}}}
	if got := r.unlearnedCandidateTargets(false, l, nil); len(got) != 1 || got[0].target.Port != 45001 {
		t.Fatalf("live memo not preferred: %v", got)
	}
	if got := r.unlearnedCandidateTargets(true, l, nil); len(got) != 0 {
		t.Fatal("dedicated socket duplicate after memo write")
	}
	if got := r.unlearnedCandidateTargets(false, l, &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: 45001}); len(got) != 0 {
		t.Fatal("would echo to sender")
	}
	l.binding.generation++
	if got := r.unlearnedCandidateTargets(false, l, nil); len(got) != 1 || got[0].target.Port != 45002 {
		t.Fatal("old session memo overrode fresh probe")
	}
	l.learnedEndpoint = &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: 46008}
	if got := r.unlearnedCandidateTargets(false, l, nil); len(got) != 0 {
		t.Fatal("new candidates after learning")
	}
}
