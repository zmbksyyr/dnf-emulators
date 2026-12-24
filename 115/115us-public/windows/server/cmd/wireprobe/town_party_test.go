// [115US-NEW:town-party] 二开新增（上游基线无此文件）
package main

import (
	"dfolan/internal/catalog"
	"dfolan/internal/character"
	"dfolan/internal/database"
	"dfolan/internal/game/protocol"
	"dfolan/internal/game/wire"
	"dfolan/internal/world"
	"encoding/binary"
	"net"
	"testing"
	"time"
)

type realPartyFixture struct {
	c     *gameConnection
	out   *recordingConnection
	hub   *lanHub
	fleet *townPartyFleet
	pA    *lanPeer
	pB    *lanPeer
	bOut  *recordingConnection
	cOut  *recordingConnection
}

func newRealPartyFixture(t *testing.T) *realPartyFixture {
	c, out, _ := newDispatchTestClient()
	hub := newLanHub()
	c.hub = hub
	c.selectedCharacterID = 2
	chars := &character.Service{ChannelContext: [2]byte{3, 86}}
	pA := &lanPeer{roleID: 2, actorID: 3, info: []byte{0, 1, 0, 3, 86}}
	pA.send = c.output.send
	bOut := &recordingConnection{}
	bOutput := newConnectionOutput(bOut, make([]byte, wire.SessionKeyBytes), "pb", func(map[string]any) {})
	pB := &lanPeer{roleID: 5, actorID: 8, info: []byte{0, 1, 0, 3, 86}}
	pB.send = bOutput.send
	hub.add(pA)
	hub.add(pB)
	hub.publish(pA, 1, 38, 0, 500, 200, false)
	hub.publish(pB, 1, 38, 0, 600, 200, false)
	hub.mu.Lock()
	pA.udpKey, pA.nativeReady = 0x11111111, true
	pB.udpKey, pB.nativeReady = 0x22222222, true
	hub.mu.Unlock()
	c.worldState = &worldSession{hub: hub, peer: pA, account: 12, characters: chars, role: database.Character{ID: 2, AccountID: 12, WireID: 3}}
	c.peer = "127.0.0.1:32000"
	return &realPartyFixture{c: c, out: out, hub: hub, fleet: hub.townParties, pA: pA, pB: pB, bOut: bOut}
}

// realInvite builds a CMD10 invitation body for the given target actor.
func realInvite(actor uint16) []byte {
	p := make([]byte, 16)
	binary.LittleEndian.PutUint16(p, actor)
	return p
}

// realConnectionCheck builds a CMD2116 mode1 report for one slot and mask.
func realConnectionCheck(slot uint16, mask uint32) []byte {
	p := make([]byte, 23)
	binary.LittleEndian.PutUint32(p[13:], 1)
	binary.LittleEndian.PutUint16(p[17:], slot)
	binary.LittleEndian.PutUint32(p[19:], mask)
	return p
}

type realFrame struct {
	kind    byte
	id      uint16
	payload []byte
}

// walkServerFrames slices a recording into decrypted (kind, id, payload) rows.
func walkServerFrames(t *testing.T, raw []byte) []realFrame {
	t.Helper()
	var frames []realFrame
	for len(raw) >= wire.ServerHeaderSize {
		size := int(binary.LittleEndian.Uint32(raw[3:]))
		if size < wire.ServerHeaderSize || size > len(raw) {
			t.Fatalf("corrupt frame stream %x", raw)
		}
		payload, e := wire.DecryptPayload(make([]byte, wire.SessionKeyBytes), binary.LittleEndian.Uint16(raw[1:]), raw[wire.ServerHeaderSize:size])
		if e != nil {
			t.Fatalf("decrypt: %v", e)
		}
		frames = append(frames, realFrame{raw[0], binary.LittleEndian.Uint16(raw[1:]), payload})
		raw = raw[size:]
	}
	if len(raw) != 0 {
		t.Fatalf("trailing bytes %x", raw)
	}
	return frames
}

func TestRealTownPartyInviteTransportLeave(t *testing.T) {
	f := newRealPartyFixture(t)
	// CMD2 report is captured as diagnostics before anything else.
	cmd2 := make([]byte, 15)
	cmd2[0] = 5
	copy(cmd2[1:5], net.IPv4(192, 168, 31, 131).To4())
	copy(cmd2[5:9], net.IPv4(192, 168, 31, 131).To4())
	binary.BigEndian.PutUint16(cmd2[9:11], 51228)
	if f.c.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 2}, plaintext: cmd2, verified: true}) != dispatchHandled {
		t.Fatal("CMD2 report not handled")
	}
	f.hub.mu.Lock()
	seen := f.pA.cmd2Seen && f.pA.cmd2Port == 51228
	f.hub.mu.Unlock()
	if !seen {
		t.Fatal("CMD2 report not stored")
	}

	out := f.out
	out.Reset()
	if f.c.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 10}, plaintext: realInvite(8), verified: true}) != dispatchHandled {
		t.Fatal("invite not handled")
	}
	party := f.fleet.parties[f.pA]
	if party == nil || f.fleet.membership[f.pA] != party || f.fleet.membership[f.pB] != party {
		t.Fatal("party not registered both ways")
	}
	frames := walkServerFrames(t, out.Bytes())
	if len(frames) != 4 || frames[0].kind != 1 || frames[0].id != 10 || frames[0].payload[0] != 1 {
		t.Fatalf("inviter ACK sequence wrong %+v", frames)
	}
	if frames[1].kind != 0 || frames[1].id != 11 {
		t.Fatal("inviter endpoints missing")
	}
	if frames[1].payload[0] != 1 || binary.LittleEndian.Uint16(frames[1].payload[1:3]) != 8 {
		t.Fatalf("inviter endpoints must announce the target actor")
	}
	if frames[2].kind != 0 || frames[2].id != 9 || binary.LittleEndian.Uint16(frames[2].payload[71:]) != 3 || binary.LittleEndian.Uint16(frames[2].payload[88:]) != 8 {
		t.Fatalf("inviter roster wrong %x", frames[2].payload)
	}
	if frames[3].kind != 0 || frames[3].id != 153 || frames[3].payload[0] != 1 || binary.LittleEndian.Uint16(frames[3].payload[1:3]) != 8 || frames[3].payload[3] != 100 {
		t.Fatalf("inviter town vitals for the target missing %+v", frames[3])
	}
	bFrames := walkServerFrames(t, f.bOut.Bytes())
	if len(bFrames) != 3 || bFrames[0].kind != 0 || bFrames[0].id != 11 || bFrames[1].id != 9 || bFrames[2].id != 153 {
		t.Fatalf("target must receive endpoints, roster and vitals without a dismissal %+v", bFrames)
	}
	if bFrames[0].payload[0] != 1 || binary.LittleEndian.Uint16(bFrames[0].payload[1:3]) != 3 {
		t.Fatal("target endpoints must announce the inviter actor")
	}
	if binary.LittleEndian.Uint16(bFrames[1].payload[71:]) != 3 || binary.LittleEndian.Uint16(bFrames[1].payload[88:]) != 8 {
		t.Fatalf("target roster wrong %x", bFrames[1].payload)
	}

	// Native UDP handshake: the inviter's client talks to the socket that
	// impersonates the target, exactly like the robot flow.
	tA := party.transports[f.pA]
	tA.mu.Lock()
	sockB := tA.peers[0]
	tA.mu.Unlock()
	conn, e := net.DialTimeout("udp", sockB.conn.LocalAddr().String(), time.Second)
	if e != nil {
		t.Fatal(e)
	}
	defer conn.Close()
	body, e := protocol.PartyCheckConnectUDP115(0, 4, 1, 3)
	if e != nil {
		t.Fatal(e)
	}
	packet, e := wire.EncodeNativeUDP115(0, 0x11111111, 0, body)
	if e != nil {
		t.Fatal(e)
	}
	if _, e := conn.Write(packet); e != nil {
		t.Fatal(e)
	}
	conn.SetReadDeadline(time.Now().Add(2 * time.Second))
	reply := make([]byte, 512)
	n, e := conn.Read(reply)
	if e != nil {
		t.Fatal(e)
	}
	_, _, plain, e := wire.DecodeNativeUDP115(reply[:n], sockB.key)
	if e != nil {
		t.Fatal(e)
	}
	if plain[3] != 1 || plain[4] != 4 || binary.LittleEndian.Uint16(plain[6:]) != 8 {
		t.Fatalf("socket did not impersonate the target %x", plain)
	}
	// The CMD2116 report completes the inviter's proof with NOTI2373.
	out.Reset()
	if f.c.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 2116}, plaintext: realConnectionCheck(1, 2), verified: true}) != dispatchHandled {
		t.Fatal("connection check not handled")
	}
	frames = walkServerFrames(t, out.Bytes())
	if len(frames) != 1 || frames[0].id != 2373 || frames[0].payload[3] != 2 {
		t.Fatalf("connection result wrong %+v", frames)
	}

	// Duplicate invitation: ACK only, no new sockets.
	tA.mu.Lock()
	before := len(tA.peers)
	tA.mu.Unlock()
	out.Reset()
	if f.c.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 10}, plaintext: realInvite(8), verified: true}) != dispatchHandled {
		t.Fatal("duplicate invite not handled")
	}
	frames = walkServerFrames(t, out.Bytes())
	if len(frames) != 1 || frames[0].id != 10 || frames[0].payload[0] != 1 {
		t.Fatalf("duplicate invite must only ACK %+v", frames)
	}
	tA.mu.Lock()
	after := len(tA.peers)
	tA.mu.Unlock()
	if before != after {
		t.Fatal("duplicate invite rebuilt sockets")
	}

	// The inviter leaves: both sides are dismissed and the fleet empties.
	out.Reset()
	f.bOut.Reset()
	if f.c.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 13}, plaintext: make([]byte, 4), verified: true}) != dispatchHandled {
		t.Fatal("leave not handled")
	}
	if len(f.fleet.parties) != 0 || len(f.fleet.membership) != 0 {
		t.Fatal("fleet not emptied")
	}
	frames = walkServerFrames(t, out.Bytes())
	if len(frames) != 3 || frames[0].id != 13 || frames[1].id != 10 || frames[2].id != 9 {
		t.Fatalf("leaver dismissal wrong %+v", frames)
	}
	bFrames = walkServerFrames(t, f.bOut.Bytes())
	if len(bFrames) != 2 || bFrames[0].id != 10 || bFrames[1].id != 9 {
		t.Fatalf("remaining member dismissal wrong %+v", bFrames)
	}
}

func TestRealTownPartyExpandKickAndRejects(t *testing.T) {
	f := newRealPartyFixture(t)
	c := f.c
	if c.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 10}, plaintext: realInvite(8), verified: true}) != dispatchHandled {
		t.Fatal("invite B failed")
	}
	// Third member joins through expansion.
	cOut := &recordingConnection{}
	cOutput := newConnectionOutput(cOut, make([]byte, wire.SessionKeyBytes), "pc", func(map[string]any) {})
	pC := &lanPeer{roleID: 7, actorID: 11, info: []byte{0, 1, 0, 3, 86}}
	pC.send = cOutput.send
	f.hub.add(pC)
	f.hub.publish(pC, 1, 38, 0, 700, 200, false)
	f.hub.mu.Lock()
	pC.udpKey, pC.nativeReady = 0x33333333, true
	f.hub.mu.Unlock()
	f.bOut.Reset()
	if c.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 10}, plaintext: realInvite(11), verified: true}) != dispatchHandled {
		t.Fatal("invite C failed")
	}
	party := f.fleet.parties[f.pA]
	if party == nil || len(party.members) != 3 || party.members[2] != pC {
		t.Fatal("expansion failed")
	}
	bFrames := walkServerFrames(t, f.bOut.Bytes())
	if len(bFrames) != 3 || bFrames[0].id != 11 || bFrames[0].payload[0] != 2 || bFrames[2].id != 153 {
		t.Fatalf("existing member endpoints not refreshed %+v", bFrames)
	}
	if binary.LittleEndian.Uint16(bFrames[0].payload[23:25]) != 11 {
		t.Fatal("existing member endpoints missing newcomer actor")
	}
	if binary.LittleEndian.Uint16(bFrames[1].payload[105:]) != 11 {
		t.Fatalf("existing member roster missing newcomer %x", bFrames[1].payload)
	}
	if bFrames[2].payload[0] != 2 || binary.LittleEndian.Uint16(bFrames[2].payload[1:3]) != 3 || binary.LittleEndian.Uint16(bFrames[2].payload[7:9]) != 11 {
		t.Fatalf("existing member vitals must list the other two members %+v", bFrames[2])
	}
	cFrames := walkServerFrames(t, cOut.Bytes())
	if len(cFrames) != 3 || cFrames[0].id != 11 || cFrames[1].id != 9 || cFrames[2].id != 153 {
		t.Fatalf("newcomer announcement wrong %+v", cFrames)
	}

	// The owner kicks seat 2: C is dismissed, the survivors are refreshed.
	f.out.Reset()
	f.bOut.Reset()
	cOut.Reset()
	if c.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 14}, plaintext: []byte{2}, verified: true}) != dispatchHandled {
		t.Fatal("kick not handled")
	}
	if len(party.members) != 2 || len(f.fleet.membership) != 2 {
		t.Fatal("kick did not shrink the party")
	}
	cFrames = walkServerFrames(t, cOut.Bytes())
	if len(cFrames) != 2 || cFrames[0].id != 10 || cFrames[1].id != 9 {
		t.Fatalf("kicked member dismissal wrong %+v", cFrames)
	}
	bFrames = walkServerFrames(t, f.bOut.Bytes())
	if len(bFrames) != 3 || bFrames[0].id != 11 || bFrames[0].payload[0] != 1 || bFrames[2].id != 153 {
		t.Fatalf("survivor endpoints not refreshed after kick %+v", bFrames)
	}
	frames := walkServerFrames(t, f.out.Bytes())
	if len(frames) != 4 || frames[0].id != 14 || frames[1].id != 11 || frames[2].id != 9 || frames[3].id != 153 {
		t.Fatalf("owner refresh after kick wrong %+v", frames)
	}

	// Inviting a member of another party is refused with the generic error.
	other := &lanPeer{roleID: 9, actorID: 21, info: []byte{0, 1, 0, 3, 86}}
	other.send = func(byte, uint16, []byte) error { return nil }
	f.hub.add(other)
	f.hub.publish(other, 1, 38, 0, 800, 200, false)
	f.fleet.mu.Lock()
	f.fleet.membership[other] = &townParty{id: 400, identity: [2]byte{3, 86}, owner: other, members: []*lanPeer{other}, transports: map[*lanPeer]*townRobotTransport{}}
	f.fleet.mu.Unlock()
	f.out.Reset()
	if c.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 10}, plaintext: realInvite(21), verified: true}) != dispatchHandled {
		t.Fatal("busy-target invite not handled")
	}
	frames = walkServerFrames(t, f.out.Bytes())
	if len(frames) != 1 || frames[0].id != 10 || frames[0].payload[0] != 0 || frames[0].payload[1] != 3 {
		t.Fatalf("busy target must be refused with error3 %+v", frames)
	}
	f.fleet.mu.Lock()
	delete(f.fleet.membership, other)
	f.fleet.mu.Unlock()

	// A robot actor falls through to the next station.
	f.out.Reset()
	if c.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 10}, plaintext: realInvite(65534), verified: true}) != dispatchNext {
		t.Fatal("robot target must fall through")
	}
	if f.out.Len() != 0 {
		t.Fatal("fall-through must not emit frames")
	}

	// Unknown native key on the target is refused until it enters the world.
	stranger := &lanPeer{roleID: 11, actorID: 31, info: []byte{0, 1, 0, 3, 86}}
	stranger.send = func(byte, uint16, []byte) error { return nil }
	f.hub.add(stranger)
	f.hub.publish(stranger, 1, 38, 0, 900, 200, false)
	f.out.Reset()
	if c.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 10}, plaintext: realInvite(31), verified: true}) != dispatchHandled {
		t.Fatal("unready target invite not handled")
	}
	frames = walkServerFrames(t, f.out.Bytes())
	if len(frames) != 1 || frames[0].payload[0] != 0 || frames[0].payload[1] != 3 {
		t.Fatalf("unready target must be refused %+v", frames)
	}

	t.Cleanup(func() {
		f.fleet.mu.Lock()
		defer f.fleet.mu.Unlock()
		for _, p := range f.fleet.parties {
			f.fleet.dissolveLocked(p, false)
		}
	})
}

// standbyRealPartyFixture 把既有真人组队场景搬到末世录待机区：频道 Type 119、
// 城镇 239 是该频道专属城镇，所以 channelWorldIsolated 与 specialTowns 都为真，
// 并且待机区同时挂在 raid 入口表上。20261026 12:44 云日志里就是这三道判定把
// 真人邀请一律拒成「ordinary public town required」，客户端表现为「对方已退出
// 游戏 / 队伍已解散」，即反馈单的「启示录无法组队」。
func standbyRealPartyFixture(t *testing.T, channelType uint32, town uint32) *realPartyFixture {
	t.Helper()
	f := newRealPartyFixture(t)
	f.hub.publish(f.pA, 1, town, 1, 500, 200, false)
	f.hub.publish(f.pB, 1, town, 1, 600, 200, false)
	f.c.worldState.channelType = channelType
	f.c.worldState.channelWorldIsolated = true
	f.c.worldState.specialTowns = map[uint32]bool{town: true}
	f.c.worldState.state.Position = database.WorldPosition{Town: town, Area: 1}
	// gatewayRuntime 是 gameConnection 的嵌入指针，hub/channelTowns/raidEntrances
	// 都挂在它上面；整体替换会把 hub 清成 nil，组队第一句就落 dispatchNext。
	f.c.gatewayRuntime.hub = f.hub
	f.c.channelTowns = map[uint32]catalog.TownArea{channelType: {TownID: town, AreaID: 1}}
	f.c.raidEntrances = map[uint32]catalog.RaidEntrance{channelType: {Path: "native.ctp", MemberMax: 4, StartMinimum: 1, PartyMax: 4}}
	f.out.Reset()
	return f
}

func cleanupRealParties(f *realPartyFixture) func() {
	return func() {
		f.fleet.mu.Lock()
		defer f.fleet.mu.Unlock()
		for _, p := range f.fleet.parties {
			f.fleet.dissolveLocked(p, false)
		}
	}
}

// 待机区必须放行真人邀请：应答与名册沿用城镇真人组队那条已跑通的链路
// （ACK10 action1 + NOTI11 端点 + NOTI9 名册），不新增任何报文形状。
func TestRealTownPartyApocalypseStandbyInvite(t *testing.T) {
	f := standbyRealPartyFixture(t, apocalypseChannelType, 239)
	t.Cleanup(cleanupRealParties(f))
	if f.c.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 10}, plaintext: realInvite(8), verified: true}) != dispatchHandled {
		t.Fatal("standby invitation not handled")
	}
	party := f.fleet.parties[f.pA]
	if party == nil || f.fleet.membership[f.pA] != party || f.fleet.membership[f.pB] != party {
		t.Fatal("standby party not registered both ways")
	}
	frames := walkServerFrames(t, f.out.Bytes())
	if len(frames) != 4 || frames[0].id != 10 || frames[0].payload[0] != 1 || frames[1].id != 11 || frames[2].id != 9 || frames[3].id != 153 {
		t.Fatalf("standby invite must ACK then publish endpoints, roster and vitals: %+v", frames)
	}
	// 待机区「创建队伍」的单人 bootstrap 名册（队号 9999、成员数 1）不得覆盖
	// 已经成立的共享名册，否则客户端只剩自己而服务端 fleet 仍是多人。
	handled, _, err := f.c.worldState.apocalypseStandbyPartyHandle(12, apocalypseStandbyPartyRequest("2221", 4, protocol.ApocalypsePartyMode115))
	if !handled || err == nil {
		t.Fatalf("standby create must refuse while in a real party: handled=%v err=%v", handled, err)
	}
}

// 放行只针对末世录待机区：其它频道独占城镇的结论保持不变。
func TestRealTownPartyOtherIsolatedTownStillRejected(t *testing.T) {
	f := standbyRealPartyFixture(t, 81, 240)
	if f.c.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 10}, plaintext: realInvite(8), verified: true}) != dispatchHandled {
		t.Fatal("isolated town invitation not handled")
	}
	if f.fleet.parties[f.pA] != nil || f.fleet.membership[f.pB] != nil {
		t.Fatal("isolated channel town must not form a real party")
	}
	frames := walkServerFrames(t, f.out.Bytes())
	if len(frames) != 1 || frames[0].id != 10 || frames[0].payload[0] != 0 || frames[0].payload[1] != 3 {
		t.Fatalf("isolated town invite must stay refused: %+v", frames)
	}
}

// 邀请人已被置为私有区域时，目标查找阶段就落回原有链路（不新增报文）：
// 这条走的是 hub 可见性，不是 privateArea 判据，所以断言 dispatchNext。
func TestRealTownPartyStandbyInvisibleInviterFallsThrough(t *testing.T) {
	f := standbyRealPartyFixture(t, apocalypseChannelType, 239)
	f.hub.publish(f.pA, f.pA.channel, 239, 1, 500, 200, true)
	if f.c.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 10}, plaintext: realInvite(8), verified: true}) != dispatchNext {
		t.Fatal("a private inviter must fall through to the legacy chain")
	}
	t.Cleanup(cleanupRealParties(f))
}

// 待机区的塞雷诺亚回归房（SeriaReturnWarp）属于私有区域：channelType 与专属
// 城镇两项都满足，也必须由 privateArea 判据挡发放行，退回既有的拒绝应答。
func TestRealTownPartyStandbyPrivateAreaRejected(t *testing.T) {
	f := standbyRealPartyFixture(t, apocalypseChannelType, 239)
	f.c.worldState.service = &world.Service{Catalog: catalog.WorldCatalog{Areas: map[string]catalog.WorldArea{
		catalog.AreaKey(239, 1): {SeriaReturnWarp: true},
	}}}
	if f.c.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 10}, plaintext: realInvite(8), verified: true}) != dispatchHandled {
		t.Fatal("private standby area must stay handled by the refusal")
	}
	if f.fleet.parties[f.pA] != nil || f.fleet.membership[f.pB] != nil {
		t.Fatal("private standby area must not form a real party")
	}
	frames := walkServerFrames(t, f.out.Bytes())
	if len(frames) != 1 || frames[0].payload[0] != 0 || frames[0].payload[1] != 3 {
		t.Fatalf("private standby area must be refused: %+v", frames)
	}
	// 同一场景的 CMD12 单人 bootstrap 名册仍照常应答：闸门只收紧真人邀请，
	// 建队链路本身由 TestApocalypseStandbyPartyHandler 覆盖。
	if f.fleet.membership[f.pA] != nil {
		t.Fatal("a refused invitation must not register the inviter")
	}
	t.Cleanup(cleanupRealParties(f))
}
