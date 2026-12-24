package main

import (
	"crypto/rand"
	"dfolan/internal/game/protocol"
	"dfolan/internal/game/wire"
	"encoding/binary"
	"encoding/hex"
	"fmt"
	"net"
	"os"
	"sync"
	"time"
)

// A native peer endpoint belongs to one town party/session. It never writes
// player storage and is closed before N10, disconnect or dungeon admission.
type townRobotUDP struct {
	conn            *net.UDPConn
	actor           uint16
	key             uint32
	received        byte
	reported        byte
	rejected        uint8
	nextInSequence  uint32
	nextOutSequence uint32
	remote          *net.UDPAddr
	history         [][]byte
	followSamples   uint8
	observeTotal    uint16
	observeEpoch    uint32
	observeCount    uint8
	nextReliableIn  uint32
	nextReliableOut uint32
	reliableIn      map[uint32][][]byte
	pendingReliable map[uint32]*robotReliablePending
	roomSync        map[uint16][]byte
}
type townRobotTransport struct {
	nativeAI       robotNativeAI
	authorityPath  string
	authorityLast  time.Time
	authorityError bool
	mu             sync.Mutex
	ownerActor     uint16
	ownerKey       uint32
	ownerSlot      byte
	partySeats     map[uint16]byte // nil for the existing robot seat-zero layout
	peers          []*townRobotUDP
	closed         bool
	completed      bool
	room           *[2]uint16
	observeEpoch   uint32
	roomLoading    bool
	send           func(byte, uint16, []byte) error
	event          func(map[string]any)
	// >>> [115US-MOD:town-party] 城镇组队/机器人
	// openRemote 放开 socket 绑定与远端校验：真人群组的每个成员各持一个
	// transport，其 socket 要接住**跨机**客户端发来的原生 UDP；机器人组队
	// 的既有行为（绑 127.0.0.1、只收 loopback）在零值下完全不变。
	openRemote bool
	// advertiseIP 是 NOTI11 端点行里对外公告的服务端 IP；零值保持既有的
	// 127.0.0.1 硬编码。握手、可靠传输与 finishLocked 一律不受影响。
	advertiseIP [4]byte
	// forward 非 nil 时启用真人中继：房间数据不再按机器人逻辑回显/合成，
	// 而是经 lookup 找到目标成员 transport 后从其镜像 socket 原样发出。
	forward  *partyUDPForward
	partyMap uint32
	// >>> [115US-MOD:party-relay-evidence] 真人副本中继观测
	// The shared 8-per-peer envelope/reject budget is already spent while the
	// pair is still in town, so a dungeon-phase relay silence is
	// indistinguishable from a dungeon-phase traffic silence in the log. These
	// counters are per map and per reason; they name the failing gate only and
	// never hold keys, payloads or raw bytes.
	relayMap       uint32
	relayFrames    uint32
	relaySummaries uint32
	relaySeen      map[string]uint16
	// <<< [115US-MOD:party-relay-evidence]
}

// partyUDPForward 是真人组队副本的服务端 UDP 中继表：按目标 actor 找到其
// transport，然后把数据从该 transport 中镜像源 owner 的 socket 发出。
type partyUDPForward struct {
	lookup func(actor uint16) *townRobotTransport
}

func (t *townRobotTransport) forwarder() *partyUDPForward {
	t.mu.Lock()
	defer t.mu.Unlock()
	return t.forward
}

func (t *townRobotTransport) setForwarder(f *partyUDPForward) {
	t.mu.Lock()
	defer t.mu.Unlock()
	t.forward = f
}

// >>> [115US-MOD:party-relay-evidence] 真人副本中继观测
func innerOpcode115(p []byte) uint16 {
	if len(p) < 3 {
		return 0
	}
	return binary.LittleEndian.Uint16(p[1:])
}

// relayEvidenceLocked records at most three frames per gate and per inner
// opcode, plus eight periodic summaries, for one dungeon map. Caller holds
// the reporting transport's lock.
func (t *townRobotTransport) relayEvidenceLocked(reason string, from uint16, opcode uint16, size int) {
	if t.closed || t.event == nil {
		return
	}
	if t.relayMap != t.partyMap {
		t.relayMap, t.relayFrames, t.relaySummaries = t.partyMap, 0, 0
		for key := range t.relaySeen {
			delete(t.relaySeen, key)
		}
	}
	t.relayFrames++
	if t.relaySeen == nil {
		t.relaySeen = make(map[string]uint16, 4)
	}
	key := fmt.Sprintf("%s/%d", reason, opcode)
	seen := t.relaySeen[key]
	t.relaySeen[key] = seen + 1
	periodic := reason == "sent" && t.relayFrames%64 == 0 && t.relaySummaries < 8
	if seen >= 3 && !periodic {
		return
	}
	if periodic {
		t.relaySummaries++
	}
	var room any
	if t.room != nil {
		room = *t.room
	}
	t.event(map[string]any{"kind": "town_real_party_udp_relay", "to_actor": t.ownerActor, "from_actor": from, "reason": reason, "inner_opcode": opcode, "bytes": size, "room": room, "map": t.partyMap, "frames": t.relayFrames, "sample": seen + 1})
}

// <<< [115US-MOD:party-relay-evidence]

// >>> [115US-MOD:party-relay-wide] 真人副本中继范围开关
// Cloud 2026-10-27 11:05Z: the first field run that relayed every non-probe
// unreliable opcode ended with the captain's client dead 15s after loading
// while the member played on. Movement (inner opcode 4) is the only payload
// proven to reach a working client, so the widened relay stays opt-in until
// town_real_party_udp_relay says what the peer client cannot consume.
func partyRelayWide() bool {
	return os.Getenv("DFO_PARTY_UDP_RELAY_WIDE") == "1"
}

// <<< [115US-MOD:party-relay-wide]

// forwardUnreliable 把 unreliable 移动帧原样中继到目标成员客户端。
func (t *townRobotTransport) forwardUnreliable(peer *townRobotUDP, p []byte) {
	opcode := innerOpcode115(p)
	t.mu.Lock()
	room := t.room
	closed := t.closed || !t.completed
	fwd := t.forward
	mapID := t.partyMap
	if closed || room == nil || fwd == nil || fwd.lookup == nil {
		reason := "source_no_forward"
		switch {
		case closed:
			reason = "source_closed"
		case room == nil:
			reason = "source_no_room"
		}
		t.relayEvidenceLocked(reason, peer.actor, opcode, len(p))
		t.mu.Unlock()
		return
	}
	t.mu.Unlock()
	dest := fwd.lookup(peer.actor)
	if dest == nil {
		t.mu.Lock()
		t.relayEvidenceLocked("no_dest", peer.actor, opcode, len(p))
		t.mu.Unlock()
		return
	}
	dest.mu.Lock()
	defer dest.mu.Unlock()
	if dest.closed || !dest.completed || dest.forward != fwd || dest.room == nil || *dest.room != *room || dest.partyMap != mapID {
		reason := "dest_map"
		switch {
		case dest.closed:
			reason = "dest_closed"
		case !dest.completed:
			reason = "dest_incomplete"
		case dest.forward != fwd:
			reason = "dest_forward"
		case dest.room == nil:
			reason = "dest_no_room"
		case *dest.room != *room:
			reason = "dest_room"
		}
		dest.relayEvidenceLocked(reason, t.ownerActor, opcode, len(p))
		return
	}
	for i, q := range dest.peers {
		if q.actor != t.ownerActor || q.remote == nil {
			continue
		}
		raw, e := wire.EncodeNativeUDP115(dest.wireSlotLocked(q, byte(i+1)), q.key, q.nextOutSequence, p)
		if e != nil {
			dest.relayEvidenceLocked("encode", t.ownerActor, opcode, len(p))
			return
		}
		if _, e = q.conn.WriteToUDP(raw, q.remote); e != nil {
			dest.relayEvidenceLocked("write", t.ownerActor, opcode, len(p))
			return
		}
		q.nextOutSequence++
		dest.relayEvidenceLocked("sent", t.ownerActor, opcode, len(p))
		return
	}
	dest.relayEvidenceLocked("no_socket", t.ownerActor, opcode, len(p))
}

// forwardReliable 把 reliable 移动帧经目标 transport 的可靠通道中继。
func (t *townRobotTransport) forwardReliable(peer *townRobotUDP, p []byte) {
	t.mu.Lock()
	room := t.room
	closed := t.closed || !t.completed
	fwd := t.forward
	mapID := t.partyMap
	t.mu.Unlock()
	if closed || room == nil || fwd == nil || fwd.lookup == nil {
		return
	}
	dest := fwd.lookup(peer.actor)
	if dest == nil {
		return
	}
	dest.mu.Lock()
	defer dest.mu.Unlock()
	if dest.closed || !dest.completed || dest.forward != fwd || dest.room == nil || *dest.room != *room || dest.partyMap != mapID {
		return
	}
	for i, q := range dest.peers {
		if q.actor != t.ownerActor {
			continue
		}
		dest.sendReliableLocked(q, byte(i+1), p)
		return
	}
}

// forwardRoomSync 把房间同步命令中继到目标成员客户端。
func (t *townRobotTransport) forwardRoomSync(peer *townRobotUDP, p []byte) {
	t.mu.Lock()
	body, err := protocol.RealPartyRoomSync115(p, t.ownerSlot)
	room := t.room
	closed := t.closed || !t.completed
	fwd := t.forward
	mapID := t.partyMap
	t.mu.Unlock()
	if err != nil || closed || room == nil || fwd == nil || fwd.lookup == nil {
		return
	}
	dest := fwd.lookup(peer.actor)
	if dest == nil {
		return
	}
	dest.mu.Lock()
	defer dest.mu.Unlock()
	if dest.closed || !dest.completed || dest.forward != fwd || dest.room == nil || *dest.room != *room || dest.partyMap != mapID {
		return
	}
	for i, q := range dest.peers {
		if q.actor != t.ownerActor {
			continue
		}
		slot := byte(i + 1)
		// Both clients share the same native roster. Rewriting a real
		// captain's seat zero to a socket index corrupts the inner identity.
		dest.sendReliableLocked(q, slot, body)
		return
	}
	// <<< [115US-MOD:town-party]
}

func (client *gameConnection) townRobotNativeKey() (uint32, error) {
	// Live native LOGIN global matches payload[5:9]. Success cursor is1,
	// followed by four u8 reads and u32 key; rechecked against actual fixture.
	raw := client.responses[1]
	if len(raw) <= wire.ServerHeaderSize || raw[0] != 1 || binary.LittleEndian.Uint16(raw[1:]) != 1 {
		return 0, fmt.Errorf("native login response unavailable")
	}
	p, e := wire.DecryptPayload(client.keys, 1, raw[wire.ServerHeaderSize:])
	if e != nil || len(p) < 9 || p[0] != 1 {
		return 0, fmt.Errorf("native login peer key unavailable")
	}
	return binary.LittleEndian.Uint32(p[5:9]), nil
}

func (t *townRobotTransport) add(actor uint16) error {
	var material [4]byte
	if _, e := rand.Read(material[:]); e != nil {
		return e
	}
	key := binary.LittleEndian.Uint32(material[:])
	if key == 0 {
		key = 1
	}
	// >>> [115US-MOD:town-party] 城镇组队/机器人
	bind := &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)}
	if t.openRemote {
		// Cross-machine real players must reach this socket, so it binds every
		// interface. Robot parties keep the loopback-only binding.
		bind = &net.UDPAddr{IP: net.IPv4zero}
	}
	conn, e := net.ListenUDP("udp4", bind)
	// <<< [115US-MOD:town-party]
	if e != nil {
		return e
	}
	t.mu.Lock()
	if t.closed || len(t.peers) >= 3 {
		t.mu.Unlock()
		conn.Close()
		return fmt.Errorf("party transport closed or full")
	}
	p := &townRobotUDP{conn: conn, actor: actor, key: key}
	slot := byte(len(t.peers) + 1)
	t.peers = append(t.peers, p)
	t.completed = false
	t.mu.Unlock()
	go t.receive(p, slot)
	go t.resendReliable(p)
	return nil
}

func (t *townRobotTransport) endpoints() ([]byte, error) {
	t.mu.Lock()
	defer t.mu.Unlock()
	// >>> [115US-MOD:town-party] 城镇组队/机器人
	advertised := [4]byte{127, 0, 0, 1}
	if t.advertiseIP != ([4]byte{}) {
		advertised = t.advertiseIP
	}
	// <<< [115US-MOD:town-party]
	var rows []protocol.PartyPeerEndpoint115
	for _, p := range t.peers {
		// >>> [115US-MOD:town-party] 城镇组队/机器人
		rows = append(rows, protocol.PartyPeerEndpoint115{Actor: p.actor, IP: advertised, Port: uint16(p.conn.LocalAddr().(*net.UDPAddr).Port), Key: p.key, MTU: 512})
		// <<< [115US-MOD:town-party]
	}
	// 512 is the native MTU advertised in the captured local CMD2; this
	// handshake is8 bytes and never enters the reliable fragmentation path.
	return protocol.PartyPeerEndpoints115(rows)
}

func (t *townRobotTransport) close() {
	t.mu.Lock()
	defer t.mu.Unlock()
	if t.closed {
		return
	}
	t.closed = true
	t.publishAuthorityLocked(false, true)
	for _, p := range t.peers {
		p.conn.Close()
	}
}

func (t *townRobotTransport) finishLocked() error {
	if t.closed || t.completed || len(t.peers) == 0 {
		return nil
	}
	var masks [8]byte
	for i, p := range t.peers {
		mask := p.received & p.reported & 3
		if mask == 0 {
			return nil
		}
		slot := t.wireSlotLocked(p, byte(i+1))
		if slot >= 8 || slot == t.ownerSlot {
			return fmt.Errorf("invalid party connection seat")
		}
		masks[slot] = mask
	}
	payload, e := protocol.PartyDirectConnectionSeats115(masks)
	if e != nil {
		return e
	}
	if e = t.send(0, 2373, payload); e != nil {
		return e
	}
	t.completed = true
	t.flushRoomSyncLocked()
	t.publishAuthorityLocked(false, true)
	t.event(map[string]any{"kind": "town_robot_party_transport_ready", "direct_masks": masks, "bidirectional_udp": true, "relay": false, "attempt": "r7-wirefix1-selected-native-send-evidence"})
	return nil
}

func (t *townRobotTransport) check(r protocol.PartyConnectionCheck115) error {
	t.mu.Lock()
	defer t.mu.Unlock()
	if t.closed {
		return nil
	}
	if r.Mode == 0 {
		if r.Slot != uint16(t.ownerSlot) || r.Mask != 4 {
			return nil
		}
		t.event(map[string]any{"kind": "town_robot_party_connection_started", "members": len(t.peers), "attempt": "r7-wirefix1-selected-native-send-evidence"})
		return nil
	}
	for i, peer := range t.peers {
		if uint16(t.wireSlotLocked(peer, byte(i+1))) == r.Slot {
			peer.reported |= byte(r.Mask) & 3
			t.event(map[string]any{"kind": "town_robot_party_connection_report", "slot": r.Slot, "mask": r.Mask, "owner_actor": t.ownerActor})
			return t.finishLocked()
		}
	}
	return nil
}

// Keep only the first eight rejections per endpoint; never log raw packets or keys.
func (t *townRobotTransport) reject(peer *townRobotUDP, slot byte, reason string, size int) {
	t.mu.Lock()
	defer t.mu.Unlock()
	if t.closed || peer.rejected >= 8 {
		return
	}
	peer.rejected++
	t.event(map[string]any{"kind": "town_robot_party_udp_rejected", "slot": slot, "stage": reason, "bytes": size, "sample": peer.rejected})
	// >>> [115US-MOD:town-party] 城镇组队/机器人
}

// remove drops one peer socket, for a member that left a real-player party.
// The remaining sockets keep their connection state; callers must republish
// NOTI11/NOTI9 afterwards because seats renumber.
func (t *townRobotTransport) remove(actor uint16) {
	t.mu.Lock()
	defer t.mu.Unlock()
	for i, p := range t.peers {
		if p.actor == actor {
			p.conn.Close()
			t.peers = append(t.peers[:i], t.peers[i+1:]...)
			if t.partySeats == nil {
				for j := i; j < len(t.peers); j++ {
					t.reseatReliableLocked(t.peers[j], byte(j+2), byte(j+1))
				}
			}
			return
		}
	}
	// <<< [115US-MOD:town-party]
}

// Real-player seats compact on departure. Never use the receive goroutine's
// original slot for a subsequent response. Caller holds t.mu.
func (t *townRobotTransport) currentSlotLocked(peer *townRobotUDP, original byte) byte {
	if !t.openRemote {
		return original
	}
	for i, p := range t.peers {
		if p == peer {
			return byte(i + 1)
		}
	}
	return 0
}

func (t *townRobotTransport) receive(peer *townRobotUDP, slot byte) {
	buf := make([]byte, 4096)
	for {
		n, remote, e := peer.conn.ReadFromUDP(buf)
		if e != nil {
			return
		}
		// >>> [115US-MOD:town-party] 城镇组队/机器人
		if !t.openRemote && !remote.IP.IsLoopback() {
			// <<< [115US-MOD:town-party]
			t.reject(peer, slot, "remote", n)
			continue
		}
		t.observeUDP(peer, slot, buf[:n])
		frames, e := wire.DecodeNativeUDPDatagram115(buf[:n], t.ownerKey)
		if e != nil {
			t.reject(peer, slot, "decode", n)
			continue
		}
		for _, f := range frames {
			if f.Type == 2 {
				t.receiveUnreliable(peer, slot, remote, f.Slot, f.Sequence, f.Payload, n)
			} else {
				t.receiveReliable(peer, slot, remote, f)
			}
		}
	}
}
func (t *townRobotTransport) receiveUnreliable(peer *townRobotUDP, slot byte, remote *net.UDPAddr, sender byte, sequence uint32, p []byte, n int) {
	t.mu.Lock()
	self := t.ownerSlot
	owner := t.ownerActor
	t.mu.Unlock()
	// The 8-byte kind0/kind4 probe is answered by the relay itself and must
	// never be treated as opaque member traffic.
	probe := len(p) == 8 && p[0] == 0 && binary.LittleEndian.Uint16(p[1:]) == 0 && p[3] == self && p[4] <= 4 && p[5] == 1 && binary.LittleEndian.Uint16(p[6:]) == owner
	if sender == self && len(p) >= 4 && p[0] <= 2 && !probe && t.forwarder() != nil &&
		(partyRelayWide() || binary.LittleEndian.Uint16(p[1:]) == 4) {
		// Cloud log 2026-10-26 19:57Z: a real pair keeps sending its own
		// unreliable opcodes (59/13/68/11...) besides movement 4, and the
		// old opcode-4-only gate dropped every one of them at stage
		// "envelope", so neither client ever saw the other in the dungeon.
		// The relay must not interpret those payloads: identity is proven
		// by the sender seat, source address and monotone sequence, and the
		// frame is re-sealed under the destination's own key and seat.
		t.mu.Lock()
		valid := !t.closed && t.completed && sender == t.ownerSlot && t.currentSlotLocked(peer, slot) != 0 && peer.remote != nil &&
			peer.remote.IP.Equal(remote.IP) && peer.remote.Port == remote.Port && sequence >= peer.nextInSequence
		if valid {
			peer.nextInSequence = sequence + 1
			t.mu.Unlock()
		} else {
			reason := "identity_seat"
			switch {
			case t.closed || !t.completed:
				reason = "identity_state"
			case t.currentSlotLocked(peer, slot) == 0:
				reason = "identity_socket"
			case peer.remote == nil:
				reason = "identity_unbound"
			case !peer.remote.IP.Equal(remote.IP) || peer.remote.Port != remote.Port:
				reason = "identity_address"
			case sequence < peer.nextInSequence:
				reason = "identity_sequence"
			}
			t.relayEvidenceLocked(reason, peer.actor, innerOpcode115(p), len(p))
			t.mu.Unlock()
			return
		}
		t.forwardUnreliable(peer, p)
		return
	}
	if sender == self && len(p) >= 4 && p[0] <= 2 && binary.LittleEndian.Uint16(p[1:]) == 4 {
		t.followMovement(peer, slot, remote, sequence, p)
		return
	}
	// 14665c1c0 emits inner type0, opcode0, slot, kind, address, actor.
	if sender != self || len(p) != 8 || p[0] != 0 || binary.LittleEndian.Uint16(p[1:]) != 0 || p[3] != self || p[4] > 4 || p[5] != 1 || binary.LittleEndian.Uint16(p[6:]) != t.ownerActor {
		// Bounded evidence only: no keys or raw payloads. Validate the
		// current roster seat, never the socket index.
		if t.openRemote {
			t.mu.Lock()
			if !t.closed && peer.rejected < 8 {
				evidence := map[string]any{"kind": "town_real_party_udp_envelope", "owner_actor": t.ownerActor, "peer_actor": peer.actor, "sender_slot": sender, "expected_sender_slot": t.ownerSlot, "payload_bytes": len(p), "sample": peer.rejected + 1}
				if len(p) >= 4 {
					evidence["inner_type"], evidence["inner_opcode"], evidence["inner_slot"] = p[0], binary.LittleEndian.Uint16(p[1:]), p[3]
				}
				if len(p) == 8 && p[0] == 0 && binary.LittleEndian.Uint16(p[1:]) == 0 {
					evidence["check_kind"], evidence["address_kind"], evidence["inner_actor"] = p[4], p[5], binary.LittleEndian.Uint16(p[6:])
				}
				t.event(evidence)
			}
			t.mu.Unlock()
		}
		t.reject(peer, slot, "envelope", n)
		return
	}
	kind := p[4]
	responseKind := kind
	switch kind {
	case 0:
		responseKind = 1
	case 4:
	default:
		t.reject(peer, slot, "kind", n)
		return
	}
	// Kind4 is the native coordination probe. Reflect it from the robot's
	// own endpoint; the client then proves receipt with CMD2116 mode1/mask2.
	t.mu.Lock()
	slot = t.currentSlotLocked(peer, slot)
	if t.closed || slot == 0 || sender != t.ownerSlot || p[3] != t.ownerSlot {
		t.mu.Unlock()
		return
	}
	if sequence < peer.nextInSequence {
		t.mu.Unlock()
		return
	}
	peer.nextInSequence = sequence + 1
	peer.remote = remote
	wireSlot := t.wireSlotLocked(peer, slot)
	body, e := protocol.PartyCheckConnectUDP115(wireSlot, responseKind, 1, peer.actor)
	if e != nil {
		t.mu.Unlock()
		return
	}
	raw, e := wire.EncodeNativeUDP115(wireSlot, peer.key, peer.nextOutSequence, body)
	if e != nil {
		t.mu.Unlock()
		return
	}
	if _, e = peer.conn.WriteToUDP(raw, remote); e == nil {
		peer.nextOutSequence++
		if kind == 4 {
			peer.received |= 2
		}
		t.event(map[string]any{"kind": "town_robot_party_udp_check", "slot": slot, "actor": peer.actor, "check_kind": kind, "response_kind": responseKind, "address_kind": 1, "attempt": "r7-wirefix1-selected-native-send-evidence"})
		if e = t.finishLocked(); e != nil {
			t.event(map[string]any{"kind": "town_robot_party_transport_error", "error": e.Error()})
		}
	}
	t.mu.Unlock()
}

// setRoom is called only after native room notifications have been written.
func (t *townRobotTransport) setRoom(room *[2]uint16) {
	t.setRoomState(room, room == nil)
}

// loading is false when returning to town; late room-sync messages must not
// become pending initial state for a subsequent dungeon.
func (t *townRobotTransport) setRoomState(room *[2]uint16, loading bool) {
	t.mu.Lock()
	defer t.mu.Unlock()
	t.observeEpoch++
	t.resetNativeAILocked()
	t.room = nil
	t.roomLoading = loading
	if room != nil {
		copy := *room
		t.room = &copy
	}
	for _, p := range t.peers {
		if room == nil {
			p.roomSync = nil
		}
		p.history = nil
		p.followSamples = 0
	}
	t.flushRoomSyncLocked()
	t.publishAuthorityLocked(room != nil, true)
}
func (t *townRobotTransport) followMovement(peer *townRobotUDP, slot byte, remote *net.UDPAddr, sequence uint32, payload []byte) {
	t.followMovementFrom(peer, slot, remote, sequence, payload, false)
}
func (t *townRobotTransport) followMovementFrom(peer *townRobotUDP, slot byte, remote *net.UDPAddr, sequence uint32, payload []byte, reliable bool) {
	t.mu.Lock()
	defer t.mu.Unlock()
	slot = t.currentSlotLocked(peer, slot)
	if t.closed || slot == 0 || !t.completed || t.room == nil || peer.remote == nil || !peer.remote.IP.Equal(remote.IP) || peer.remote.Port != remote.Port || (!reliable && sequence < peer.nextInSequence) {
		return
	}
	body, e := protocol.RobotFollowMove115(payload, t.ownerActor, peer.actor, *t.room)
	if e != nil {
		return
	}
	if !reliable {
		peer.nextInSequence = sequence + 1
	}
	if t.nativeAIControlsLocked() {
		return
	}
	peer.history = append(peer.history, body)
	if len(peer.history) > 8 {
		peer.history = peer.history[1:]
	}
	// Replay a short trail, retaining the native movement scalar grammar.
	lag := int(slot) * 2
	index := len(peer.history) - 1 - lag
	if index < 0 {
		index = 0
	}
	movement := append([]byte(nil), peer.history[index]...)
	// Native145e05df0 bit4 forces an immediate position copy. Keep the first
	// room placement; subsequent owner samples use native interpolation.
	if len(peer.history) > 1 {
		movement[14] &^= 0x10
	}
	raw, e := wire.EncodeNativeUDP115(slot, peer.key, peer.nextOutSequence, movement)
	if e != nil {
		return
	}
	if _, e = peer.conn.WriteToUDP(raw, remote); e != nil {
		return
	}
	peer.nextOutSequence++
	if peer.followSamples < 3 {
		peer.followSamples++
		t.event(map[string]any{"kind": "town_robot_dungeon_follow", "slot": slot, "actor": peer.actor, "room": *t.room, "sample": peer.followSamples})
	}
}

// Explicit isolated diagnostic: bounded ciphertext only, no session keys and
// no decoding, sending or protocol changes. The owner manually reproduces once.
func (t *townRobotTransport) observeUDP(peer *townRobotUDP, slot byte, p []byte) {
	if os.Getenv("DFO_TOWN_ROBOT_UDP_OBSERVE") != "r12-observe1" || len(p) == 0 || len(p) > 4096 {
		return
	}
	t.mu.Lock()
	defer t.mu.Unlock()
	if t.closed || peer.observeTotal >= 96 {
		return
	}
	if peer.observeEpoch != t.observeEpoch {
		peer.observeEpoch = t.observeEpoch
		peer.observeCount = 0
	}
	if peer.observeCount >= 24 {
		return
	}
	peer.observeCount++
	peer.observeTotal++
	var room any
	if t.room != nil {
		room = *t.room
	}
	t.event(map[string]any{"kind": "town_robot_udp_observe", "slot": slot, "epoch": t.observeEpoch, "room": room, "sample": peer.observeCount, "total": peer.observeTotal, "bytes": len(p), "cipher_hex": hex.EncodeToString(p)})
}

// Initial state can precede either native loading completion or TCP/UDP
// coordination. Release it only after both gates; normal room transitions
// keep the established transport and retain their existing sync sequence.
func (t *townRobotTransport) flushRoomSyncLocked() {
	if t.closed || !t.completed || t.room == nil {
		return
	}
	for i, p := range t.peers {
		for _, id := range []uint16{77, 192, 195} {
			if body := p.roomSync[id]; body != nil {
				t.sendReliableLocked(p, byte(i+1), body)
			}
		}
		p.roomSync = nil
	}
}
