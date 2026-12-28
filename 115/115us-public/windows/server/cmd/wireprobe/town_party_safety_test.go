package main

import (
	"dfolan/internal/catalog"
	"dfolan/internal/dungeon"
	"dfolan/internal/game/protocol"
	"dfolan/internal/game/wire"
	"net"
	"testing"
)

func partySafetyFixture(t *testing.T) (*realPartyFixture, *townParty) {
	t.Helper()
	f := newRealPartyFixture(t)
	f.pA.partyTasks = make(chan func(*gameConnection), 16)
	f.pB.partyTasks = make(chan func(*gameConnection), 16)
	if f.c.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 10}, plaintext: realInvite(8), verified: true}) != dispatchHandled {
		t.Fatal("invite")
	}
	p := f.fleet.parties[f.pA]
	if p == nil {
		t.Fatal("party missing")
	}
	t.Cleanup(func() {
		f.fleet.mu.Lock()
		defer f.fleet.mu.Unlock()
		for _, p := range f.fleet.parties {
			f.fleet.dissolveLocked(p, false)
		}
	})
	return f, p
}

func TestRealPartyReservationBindsLeaderAndCancelsQueuedEntry(t *testing.T) {
	f, p := partySafetyFixture(t)
	completeRealPartyConnections(t, p)
	w := f.c.worldState
	s := &dungeon.Session{Room: catalog.DungeonRoom{Map: 100}, Visited: map[uint32][]protocol.DungeonMonster{}, NextEntity: 4104}
	if err := w.reserveRealPartyDungeon(p, protocol.DungeonSelection{Party: 65535}, s); err != nil {
		t.Fatal(err)
	}
	c := w.realPartyDungeon
	if s.PartySync != c.sync || c.sync.NextEntity() != 4104 {
		t.Fatal("leader not bound")
	}
	w.startRealPartyEntry(f.c, s)
	if len(f.pB.partyTasks) != 1 || !c.isAdmitted(f.pA) || c.isAdmitted(f.pB) {
		t.Fatal("entry state wrong")
	}
	f.fleet.depart(f.pB)
	(<-f.pB.partyTasks)(f.c) // Deliberately different current identity; never consult storage.
	if c.isAdmitted(f.pB) || c.pending[f.pB] {
		t.Fatal("departed member re-admitted")
	}
	if f.fleet.membership[f.pA] != p {
		t.Fatal("active survivor lost its party")
	}
	w.leaveRealPartyDungeon()
	if c.active() {
		t.Fatal("run survived final departure")
	}
	if f.fleet.membership[f.pA] != nil {
		t.Fatal("single-member party survived return to town")
	}
}

func TestRealPartyFailedIdentityDoesNotBecomeAdmitted(t *testing.T) {
	f, p := partySafetyFixture(t)
	f.fleet.mu.Lock()
	f.hub.mu.Lock()
	c := newRealPartyDungeon(p, protocol.DungeonSelection{}, catalog.DungeonMaze{}, "test-run")
	c.fleet = f.fleet
	p.run = c
	f.hub.mu.Unlock()
	f.fleet.mu.Unlock()
	c.admitted[f.pA] = true
	delete(c.pending, f.pA)
	c.admitMember(f.c.worldState, f.c, f.pB)
	if c.pending[f.pB] || c.admitted[f.pB] {
		t.Fatal("invalid identity left a ghost admission")
	}
}

func TestRealPartyExitClearsRelayAndOnlySameRoomIsPublished(t *testing.T) {
	f, p := partySafetyFixture(t)
	f.fleet.mu.Lock()
	f.hub.mu.Lock()
	c := newRealPartyDungeon(p, protocol.DungeonSelection{}, catalog.DungeonMaze{}, "test-run")
	c.fleet = f.fleet
	p.run = c
	f.hub.mu.Unlock()
	f.fleet.mu.Unlock()
	c.pending = map[*lanPeer]bool{}
	c.admitted[f.pA] = true
	c.admitted[f.pB] = true
	r := catalog.DungeonRoom{Map: 100}
	w := f.c.worldState
	w.activeDungeon = &dungeon.Session{Room: r}
	w.realPartyDungeon = c
	c.rooms[f.pA] = r
	c.rooms[f.pB] = catalog.DungeonRoom{X: 1, Map: 101}
	if plan, err := c.roomPlan(w); err != nil || len(plan) != 0 {
		t.Fatalf("other room was projected: %d %v", len(plan), err)
	}
	c.rooms[f.pB] = r
	if plan, err := c.roomPlan(w); err != nil || len(plan) != 2 {
		t.Fatalf("same room missing: %d %v", len(plan), err)
	}
	tr := p.transports[f.pA]
	tr.setForwarder(c.forward)
	c.commitRoom(w)
	if c.transportForActor(f.pA.actorID) != tr {
		t.Fatal("relay lookup missing")
	}
	w.leaveRealPartyDungeon()
	if c.transportForActor(f.pA.actorID) != nil || tr.forwarder() != nil || tr.room != nil {
		t.Fatal("old relay survived return to town")
	}
}

func TestRealPartyDisconnectKeepsOtherTwoMembers(t *testing.T) {
	f, p := partySafetyFixture(t)
	third := &lanPeer{actorID: 11, roleID: 7, info: []byte{0, 1, 0, 3, 86}, nativeReady: true, udpKey: 0x33333333, send: func(byte, uint16, []byte) error { return nil }}
	f.hub.add(third)
	f.hub.publish(third, 1, 38, 0, 700, 200, false)
	if f.c.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 10}, plaintext: realInvite(11), verified: true}) != dispatchHandled {
		t.Fatal("expansion failed")
	}
	f.hub.depart(f.pA)
	f.fleet.depart(f.pA)
	if len(f.fleet.membership) != 2 || p.owner != f.pB || f.fleet.parties[f.pB] != p {
		t.Fatal("disconnect dissolved survivors or failed to transfer leader")
	}
}

func TestRealPartySeatChangePreservesReliableSequence(t *testing.T) {
	tr := &townRobotTransport{openRemote: true, event: func(map[string]any) {}}
	for i := 0; i < 3; i++ {
		conn, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
		if err != nil {
			t.Fatal(err)
		}
		t.Cleanup(func() { conn.Close() })
		tr.peers = append(tr.peers, &townRobotUDP{conn: conn, actor: uint16(i + 1), key: 0x12345678, remote: conn.LocalAddr().(*net.UDPAddr)})
	}
	last := tr.peers[2]
	body, err := protocol.RobotRoomSync115([]byte{0, 77, 0, 0, 0, 0, 0, 0}, 3)
	if err != nil {
		t.Fatal(err)
	}
	tr.mu.Lock()
	tr.sendReliableLocked(last, 3, body)
	tr.mu.Unlock()
	if len(last.pendingReliable) != 1 {
		t.Fatal("missing pending reliable frame")
	}
	tr.remove(2)
	tr.mu.Lock()
	slot := tr.currentSlotLocked(last, 3)
	tr.mu.Unlock()
	if slot != 2 || last.nextReliableOut != 1 {
		t.Fatal("seat or reliable sequence changed incorrectly")
	}
	frames, err := wire.DecodeNativeUDPDatagram115(last.pendingReliable[0].raw, last.key)
	if err != nil || len(frames) != 1 || frames[0].Slot != 2 || frames[0].Sequence != 0 {
		t.Fatalf("old outer seat or sequence: %+v %v", frames, err)
	}
	rows, err := wire.SplitNativeUDPReliable115(frames[0].Payload)
	if err != nil || len(rows) != 1 || rows[0][3] != 2 {
		t.Fatalf("old inner room-sync seat: %x %v", rows, err)
	}
}
