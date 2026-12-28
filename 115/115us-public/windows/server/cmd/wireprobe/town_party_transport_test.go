package main

import (
	"dfolan/internal/catalog"
	"dfolan/internal/dungeon"
	"dfolan/internal/game/protocol"
	"dfolan/internal/game/wire"
	"encoding/binary"
	"net"
	"sync"
	"testing"
	"time"
)

// Exercise both ends: native UDP from each real seat followed by its TCP
// evidence. This catches the old owner=0 and remote=socket-index assumptions.
func completeRealPartyConnections(t *testing.T, party *townParty) {
	t.Helper()
	for _, member := range party.members {
		tr := party.transports[member]
		tr.mu.Lock()
		peers := append([]*townRobotUDP(nil), tr.peers...)
		self := tr.ownerSlot
		tr.mu.Unlock()
		for i, peer := range peers {
			conn, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
			if err != nil {
				t.Fatal(err)
			}
			t.Cleanup(func() { conn.Close() })
			body, err := protocol.PartyCheckConnectUDP115(self, 4, 1, member.actorID)
			if err != nil {
				t.Fatal(err)
			}
			tr.receiveUnreliable(peer, byte(i+1), conn.LocalAddr().(*net.UDPAddr), self, 0, body, len(body))
			conn.SetReadDeadline(time.Now().Add(time.Second))
			buf := make([]byte, 512)
			n, _, err := conn.ReadFromUDP(buf)
			if err != nil {
				t.Fatal(err)
			}
			frames, err := wire.DecodeNativeUDPDatagram115(buf[:n], peer.key)
			if err != nil || len(frames) != 1 {
				t.Fatalf("native reply: %v %v", frames, err)
			}
			tr.mu.Lock()
			want := tr.partySeats[peer.actor]
			tr.mu.Unlock()
			got := frames[0]
			if got.Slot != want || len(got.Payload) != 8 || got.Payload[3] != want || binary.LittleEndian.Uint16(got.Payload[6:]) != peer.actor {
				t.Fatalf("owner %d peer %d: outer/inner seat must be %d: %+v", member.actorID, peer.actor, want, got)
			}
			if err := tr.check(protocol.PartyConnectionCheck115{Mode: 1, Slot: uint16(want), Mask: 2}); err != nil {
				t.Fatal(err)
			}
		}
	}
}

func TestRealPartyMemberNativeSeatAndAdmissionGate(t *testing.T) {
	f, p := partySafetyFixture(t)
	w := f.c.worldState
	session := &dungeon.Session{Room: catalog.DungeonRoom{Map: 100}}
	if err := w.reserveRealPartyDungeon(p, protocol.DungeonSelection{}, session); err == nil || p.run != nil || w.realPartyDungeon != nil {
		t.Fatal("unconnected party reserved a dungeon")
	}
	completeRealPartyConnections(t, p)
	if !p.connectionsReadyLocked() {
		t.Fatal("all native proofs did not make party ready")
	}
	frames := walkServerFrames(t, f.bOut.Bytes())
	last := frames[len(frames)-1]
	if last.id != 2373 || last.payload[1] != 2 || last.payload[2] != 1 || last.payload[3] != 0 {
		t.Fatalf("member must receive captain proof in row zero: %+v", last)
	}
	// A reliable ACK sent by member seat1 must return as captain seat0.
	tr := p.transports[f.pB]
	peer := tr.peers[0]
	tr.mu.Lock()
	pending := &robotReliablePending{}
	peer.pendingReliable = map[uint32]*robotReliablePending{0: pending}
	peer.nextReliableOut = 1
	remote := peer.remote
	tr.mu.Unlock()
	tr.receiveReliable(peer, 1, remote, wire.NativeUDPFrame115{Type: 0, Slot: 1, Payload: []byte{1, 0, 0, 0, 0, 0}})
	tr.mu.Lock()
	remaining := len(peer.pendingReliable)
	tr.mu.Unlock()
	if remaining != 0 {
		t.Fatal("member seat1 ACK was rejected")
	}
	listener, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		t.Fatal(err)
	}
	defer listener.Close()
	tr.mu.Lock()
	peer.remote = listener.LocalAddr().(*net.UDPAddr)
	remote = peer.remote
	tr.mu.Unlock()
	tr.receiveReliable(peer, 1, remote, wire.NativeUDPFrame115{Type: 1, Slot: 1, Sequence: 0, Payload: []byte{8, 0, 0, 77, 0, 1, 0, 0, 0, 0}})
	listener.SetReadDeadline(time.Now().Add(time.Second))
	buf := make([]byte, 512)
	n, _, err := listener.ReadFromUDP(buf)
	if err != nil {
		t.Fatal(err)
	}
	ack, err := wire.DecodeNativeUDPDatagram115(buf[:n], peer.key)
	if err != nil || len(ack) != 1 || ack[0].Type != 0 || ack[0].Slot != 0 {
		t.Fatalf("reliable receipt must come from captain seat0: %+v %v", ack, err)
	}

	// Only the captain is ready: the member gate must still stop reservation.
	tr.mu.Lock()
	tr.completed = false
	tr.mu.Unlock()
	if err := w.reserveRealPartyDungeon(p, protocol.DungeonSelection{}, session); err == nil {
		t.Fatal("captain-only proof admitted party")
	}
	tr.mu.Lock()
	tr.completed = true
	tr.mu.Unlock()
	if err := w.reserveRealPartyDungeon(p, protocol.DungeonSelection{}, session); err != nil {
		t.Fatal(err)
	}
}

func TestRealPartyAllFourSeatsAndCaptainTransfer(t *testing.T) {
	actors := []uint16{25, 23, 31, 35}
	p := &townParty{transports: map[*lanPeer]*townRobotTransport{}}
	for _, actor := range actors {
		member := &lanPeer{actorID: actor}
		tr := &townRobotTransport{ownerActor: actor, ownerKey: 0x12345678, openRemote: true, send: func(byte, uint16, []byte) error { return nil }, event: func(map[string]any) {}}
		p.members = append(p.members, member)
		p.transports[member] = tr
		t.Cleanup(tr.close)
		for _, other := range actors {
			if other != actor {
				if err := tr.add(other); err != nil {
					t.Fatal(err)
				}
			}
		}
		if err := tr.setPartyRoster(actors); err != nil {
			t.Fatal(err)
		}
	}
	completeRealPartyConnections(t, p)
	if !p.connectionsReadyLocked() {
		t.Fatal("four players not ready")
	}
	// The new captain (previously seat1) must see itself as zero after removal.
	for _, member := range p.members[1:] {
		tr := p.transports[member]
		tr.remove(25)
		if err := tr.setPartyRoster(actors[1:]); err != nil {
			t.Fatal(err)
		}
		if tr.completed {
			t.Fatal("changed seats retained stale completion")
		}
	}
	tr := p.transports[p.members[1]]
	if tr.ownerSlot != 0 || tr.partySeats[31] != 1 || tr.partySeats[35] != 2 {
		t.Fatal("captain transfer mapped wrong seats")
	}
}

// 2026-10-26 云日志 19:57Z：两名真人客户端进本后各自发出的非移动 UDP opcode
// （59/13/68/11）全部在 envelope 阶段被丢弃，双方互相看不见。中继对已核实席位
// 来源的非握手帧必须原样重封转发，不解释内层负载。
func TestRealPartyOpaqueUnreliableRelay(t *testing.T) {
	t.Setenv("DFO_PARTY_UDP_RELAY_WIDE", "1")
	f, p := partySafetyFixture(t)
	completeRealPartyConnections(t, p)
	c := newRealPartyDungeon(p, protocol.DungeonSelection{}, catalog.DungeonMaze{}, "opaque-relay")
	room := catalog.DungeonRoom{Map: 100, X: 1, Y: 2}
	c.admitted[f.pA], c.admitted[f.pB] = true, true
	c.rooms[f.pA], c.rooms[f.pB] = room, room
	for _, member := range p.members {
		tr := p.transports[member]
		tr.setForwarder(c.forward)
		tr.setRoom(&[2]uint16{uint16(room.X), uint16(room.Y)})
		tr.mu.Lock()
		tr.partyMap = room.Map
		tr.mu.Unlock()
	}
	destConn, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { destConn.Close() })
	trB := p.transports[f.pB]
	trB.mu.Lock()
	var destKey uint32
	for _, q := range trB.peers {
		if q.actor == f.pA.actorID {
			q.remote = destConn.LocalAddr().(*net.UDPAddr)
			destKey = q.key
		}
	}
	trB.mu.Unlock()
	trA := p.transports[f.pA]
	trA.mu.Lock()
	srcPeer, srcSlot := trA.peers[0], trA.ownerSlot
	srcRemote := srcPeer.remote
	trA.mu.Unlock()
	// Inner opcode 59 is neither the movement envelope nor the 8-byte probe.
	body := []byte{1, 59, 0, srcSlot, 0xAA, 0xBB, 0xCC, 0xDD, 0xEE}
	trA.receiveUnreliable(srcPeer, srcSlot+1, srcRemote, srcSlot, 1, body, len(body))
	destConn.SetReadDeadline(time.Now().Add(2 * time.Second))
	buf := make([]byte, 512)
	n, _, err := destConn.ReadFromUDP(buf)
	if err != nil {
		t.Fatalf("opaque frame never reached member B: %v", err)
	}
	frames, err := wire.DecodeNativeUDPDatagram115(buf[:n], destKey)
	if err != nil || len(frames) != 1 {
		t.Fatalf("relay frame undecodable: %v %v", frames, err)
	}
	got := frames[0]
	if got.Slot != srcSlot || string(got.Payload) != string(body) {
		t.Fatalf("relay must keep the sender seat and the opaque payload: %+v", got)
	}
	// The reflected 8-byte probe must never be relayed to the peer.
	probe, err := protocol.PartyCheckConnectUDP115(srcSlot, 4, 1, f.pA.actorID)
	if err != nil {
		t.Fatal(err)
	}
	trA.receiveUnreliable(srcPeer, srcSlot+1, srcRemote, srcSlot, 2, probe, len(probe))
	destConn.SetReadDeadline(time.Now().Add(300 * time.Millisecond))
	if n, _, err := destConn.ReadFromUDP(buf); err == nil {
		t.Fatalf("probe must be answered by the relay, not forwarded: %d bytes", n)
	}
}

func TestRealPartyRelayGateAndEvidence(t *testing.T) {
	f, p := partySafetyFixture(t)
	completeRealPartyConnections(t, p)
	c := newRealPartyDungeon(p, protocol.DungeonSelection{}, catalog.DungeonMaze{}, "relay-gate")
	room := catalog.DungeonRoom{Map: 100, X: 1, Y: 2}
	c.admitted[f.pA], c.admitted[f.pB] = true, true
	c.rooms[f.pA], c.rooms[f.pB] = room, room
	var mu sync.Mutex
	seen := map[uint16][]map[string]any{}
	for _, member := range p.members {
		tr := p.transports[member]
		tr.setForwarder(c.forward)
		tr.setRoom(&[2]uint16{uint16(room.X), uint16(room.Y)})
		tr.mu.Lock()
		tr.partyMap = room.Map
		actor, upstream := tr.ownerActor, tr.event
		tr.event = func(e map[string]any) {
			if e["kind"] == "town_real_party_udp_relay" {
				mu.Lock()
				seen[actor] = append(seen[actor], e)
				mu.Unlock()
			}
			upstream(e)
		}
		tr.mu.Unlock()
	}
	destConn, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { destConn.Close() })
	trB := p.transports[f.pB]
	trB.mu.Lock()
	var destKey uint32
	for _, q := range trB.peers {
		if q.actor == f.pA.actorID {
			q.remote = destConn.LocalAddr().(*net.UDPAddr)
			destKey = q.key
		}
	}
	ownerB := trB.ownerActor
	trB.mu.Unlock()
	trA := p.transports[f.pA]
	trA.mu.Lock()
	srcPeer, srcSlot, srcRemote, ownerA := trA.peers[0], trA.ownerSlot, trA.peers[0].remote, trA.ownerActor
	trA.mu.Unlock()
	evidenced := func(actor uint16, reason string, opcode uint16) bool {
		mu.Lock()
		defer mu.Unlock()
		for _, e := range seen[actor] {
			if e["reason"] == reason && e["inner_opcode"] == opcode && e["from_actor"] != uint16(0) {
				return true
			}
		}
		return false
	}
	// destConn mirrors member B's client endpoint, so a readable frame here is
	// proof the relay wrote it under B's own key and seat.
	delivered := func(wait time.Duration) []byte {
		destConn.SetReadDeadline(time.Now().Add(wait))
		buf := make([]byte, 512)
		n, _, err := destConn.ReadFromUDP(buf)
		if err != nil {
			return nil
		}
		frames, err := wire.DecodeNativeUDPDatagram115(buf[:n], destKey)
		if err != nil || len(frames) != 1 {
			return nil
		}
		return frames[0].Payload
	}
	movement := []byte{1, 4, 0, srcSlot, 0x11, 0x22, 0x33, 0x44, 0x55}
	other := []byte{1, 59, 0, srcSlot, 0xAA, 0xBB, 0xCC, 0xDD, 0xEE}
	t.Setenv("DFO_PARTY_UDP_RELAY_WIDE", "")
	trA.receiveUnreliable(srcPeer, srcSlot+1, srcRemote, srcSlot, 1, other, len(other))
	if got := delivered(300 * time.Millisecond); got != nil {
		t.Fatalf("non-movement opcode must stay dropped by default: %v", got)
	}
	trA.receiveUnreliable(srcPeer, srcSlot+1, srcRemote, srcSlot, 2, movement, len(movement))
	if got := delivered(2 * time.Second); string(got) != string(movement) {
		t.Fatalf("movement relay must reach the peer: %v", got)
	}
	if !evidenced(ownerB, "sent", 4) {
		t.Fatal("relayed movement produced no evidence")
	}
	t.Setenv("DFO_PARTY_UDP_RELAY_WIDE", "1")
	trA.receiveUnreliable(srcPeer, srcSlot+1, srcRemote, srcSlot, 3, other, len(other))
	if got := delivered(2 * time.Second); string(got) != string(other) {
		t.Fatalf("opt-in wide relay must forward the opaque payload: %v", got)
	}
	if !evidenced(ownerB, "sent", 59) {
		t.Fatal("wide relay produced no evidence")
	}
	trA.receiveUnreliable(srcPeer, srcSlot+1, &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: 65001}, srcSlot, 4, other, len(other))
	if !evidenced(ownerA, "identity_address", 59) {
		t.Fatal("wrong source address must name the failing gate")
	}
	trB.mu.Lock()
	trB.completed = false
	trB.mu.Unlock()
	trA.receiveUnreliable(srcPeer, srcSlot+1, srcRemote, srcSlot, 5, other, len(other))
	if !evidenced(ownerB, "dest_incomplete", 59) {
		t.Fatal("incomplete destination must name the failing gate")
	}
}

func TestRealPartyMemberRoomPlanIncludesCaptainZero(t *testing.T) {
	f, p := partySafetyFixture(t)
	c := newRealPartyDungeon(p, protocol.DungeonSelection{}, catalog.DungeonMaze{}, "seat-zero")
	room := catalog.DungeonRoom{Map: 100}
	c.admitted[f.pA], c.admitted[f.pB] = true, true
	c.rooms[f.pA] = room
	w := &worldSession{peer: f.pB, activeDungeon: &dungeon.Session{Room: room}}
	plan, err := c.roomPlan(w)
	if err != nil || len(plan) != 2 {
		t.Fatalf("captain absent from member room: %d %v", len(plan), err)
	}
}
