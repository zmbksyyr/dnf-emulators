// [115US-NEW:raid-entrance] 二开新增（上游基线无此文件）
package main

import (
	"dfolan/internal/catalog"
	"dfolan/internal/database"
	"dfolan/internal/game/protocol"
	"dfolan/internal/game/wire"
	"dfolan/internal/wiretext"
	"encoding/binary"
	"encoding/json"
	"testing"
)

func raidEntranceEntryFixture() catalog.RaidEntrance {
	return catalog.RaidEntrance{
		Path:         "contents/2025/inaeduskwar/etc/inaeduskwar.etc",
		MemberMax:    8,
		PartyMax:     1,
		StartMinimum: 1,
		Waiting:      catalog.TownArea{TownID: 225, AreaID: 2, Walkable: [][4]int32{{10, 20, 300, 400}}},
	}
}

// 攻坚队名走客户端全局线路文本码页（现网 GBK），所以夹具用 wiretext.Encode
// 的字节做针，和邮箱一致；不能把 Go 字面量的 UTF-8 原文当成客户端发出来的包。
func raidCreateRequest115(t *testing.T, kind byte, title string, options [6]byte) []byte {
	t.Helper()
	name, err := wiretext.Encode(title)
	if err != nil {
		t.Fatal(err)
	}
	p := []byte{kind}
	p = binary.LittleEndian.AppendUint32(p, uint32(len(name)))
	p = append(p, name...)
	p = append(p, options[:]...)
	return binary.LittleEndian.AppendUint32(p, 0)
}

func raidEntranceTestClient(t *testing.T, channelType uint32, entry catalog.RaidEntrance) (*gameConnection, *recordingConnection, *[]map[string]any) {
	t.Helper()
	client, conn, events := newDispatchTestClient()
	client.channel = channelType
	client.channelTypes = map[uint32]uint32{channelType: channelType}
	client.channelDirectory = &catalog.ChannelDirectory{ByType: map[uint32]catalog.ChannelAttributes{channelType: {IsRaid: true, Town: int(entry.Waiting.TownID)}}}
	client.raidEntrances = map[uint32]catalog.RaidEntrance{channelType: entry}
	w := client.worldState
	w.channelType, w.serverID, w.level = channelType, 1, 115
	w.role = database.Character{ID: 2, AccountID: 1, WireID: 3, Name: "Tester", Profession: 1, State: json.RawMessage(`{"level":115,"advancement":2,"awakening":1}`)}
	w.state = database.WorldState{Position: database.WorldPosition{Town: 500, Area: 0, X: 100, Y: 100}}
	return client, conn, events
}

func sentFrameIDs(frames []realFrame) []uint16 {
	ids := make([]uint16, len(frames))
	for i, f := range frames {
		ids[i] = f.id
	}
	return ids
}

func TestRaidEntranceKindBinding(t *testing.T) {
	cases := []struct {
		channel uint32
		kind    byte
	}{
		{93, 11}, {98, 12}, {107, 12}, {111, 13}, {120, 14},
	}
	for _, tc := range cases {
		entry := raidEntranceEntryFixture()
		kind, ok := raidEntranceKind(tc.channel, entry)
		if !ok || kind != tc.kind {
			t.Fatalf("channel %d: kind=%d ok=%v, want %d", tc.channel, kind, ok, tc.kind)
		}
		// 没有来源规则的旧世代/未登记频道不进入通用接线。
		if _, ok := raidEntranceKind(83, entry); ok {
			t.Fatal("legacy Bakal prelude channel entered the generic raid flow")
		}
		if _, ok := raidEntranceKind(112, entry); ok {
			t.Fatal("channel 112 accepted without Delezie source binding")
		}
	}
	delezie := delezieModeEntryFixture(t)
	if kind, ok := raidEntranceKind(112, delezie); !ok || kind != 14 {
		t.Fatalf("CTP-bound channel 112 kind=%d ok=%v", kind, ok)
	}
}

func TestRaidEntranceDoesNotStealBakalChannel(t *testing.T) {
	entry := raidEntranceEntryFixture()
	client, _, _ := raidEntranceTestClient(t, 82, entry)
	body := raidCreateRequest115(t, 8, "巴卡尔", [6]byte{})
	if got := client.dispatchRaidEntrance(&clientRequest{frame: wire.Frame{Type: 1, ID: 656}, plaintext: body, verified: true}); got != dispatchNext {
		t.Fatalf("generic raid stage intercepted the Bakal channel: %v", got)
	}
}

func TestRaidEntranceCreateEntersWaitingRoom(t *testing.T) {
	entry := raidEntranceEntryFixture()
	client, conn, events := raidEntranceTestClient(t, 111, entry)
	body := raidCreateRequest115(t, 13, "雾岚攻坚队", [6]byte{})
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 656}, plaintext: body, verified: true}); got != dispatchHandled {
		t.Fatalf("create not handled: %v", got)
	}
	w := client.worldState
	if !w.raidWaiting || w.raidRecruitment == nil {
		t.Fatal("waiting room state not owned after create")
	}
	if w.raidRecruitment.MemberMax != 8 {
		t.Fatalf("source limits lost: %+v", w.raidRecruitment)
	}
	if w.raidRecruitment.MemberArea != 2 || w.raidRecruitment.MemberCount != 1 || w.raidRecruitment.Leader != 3 {
		t.Fatalf("recruitment record wrong: %+v", w.raidRecruitment)
	}
	// Packed growtype/stage byte: advancement 2 | awakening 1 << 4 = 0x12.
	if w.raidRecruitment.LeaderAdvancement != 0x12 {
		t.Fatalf("leader advancement not packed: %#x", w.raidRecruitment.LeaderAdvancement)
	}
	if w.state.Position.Town != 225 || w.state.Position.Area != 2 || w.state.Position.X != 160 || w.state.Position.Y != 220 {
		t.Fatalf("waiting-room spawn not applied: %+v", w.state.Position)
	}
	frames := walkServerFrames(t, conn.Bytes())
	ids := sentFrameIDs(frames)
	want := []uint16{578, 656, 23, 24}
	if len(ids) != len(want) {
		t.Fatalf("created waiting sequence %v, want %v", ids, want)
	}
	for i := range want {
		if ids[i] != want[i] {
			t.Fatalf("created waiting sequence %v, want %v", ids, want)
		}
	}
	if frames[0].kind != 0 || binary.LittleEndian.Uint32(frames[0].payload) != w.raidRecruitment.ID {
		t.Fatalf("N578 does not carry the owned team id: %x", frames[0].payload)
	}
	// wire 层把命令载荷补零到 16 字节块；只看逻辑前缀。
	if frames[1].kind != 1 || len(frames[1].payload) < 5 || frames[1].payload[0] != 1 || binary.LittleEndian.Uint32(frames[1].payload[1:]) != w.raidRecruitment.ID {
		t.Fatalf("CMD656 ack wrong: %x", frames[1].payload)
	}
	if got := binary.LittleEndian.Uint32(frames[2].payload[2:]); got != 225 {
		t.Fatalf("NOTI23 town %d", got)
	}
	if got := binary.LittleEndian.Uint32(frames[3].payload[4:]); got != 2 {
		t.Fatalf("NOTI24 area %d", got)
	}
	found := false
	for _, event := range *events {
		if event["kind"] == "raid_created_waiting" {
			found = true
			if event["member_max"] != uint32(8) || event["start_minimum"] != uint32(1) {
				t.Fatalf("created event lost source limits: %+v", event)
			}
		}
	}
	if !found {
		t.Fatal("raid_created_waiting event missing")
	}
}

func TestRaidEntranceCreateRefusals(t *testing.T) {
	entry := raidEntranceEntryFixture()
	client, conn, events := raidEntranceTestClient(t, 111, entry)
	// Native kind mismatch: channel 111 speaks kind 13.
	body := raidCreateRequest115(t, 12, "错频道", [6]byte{})
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 656}, plaintext: body, verified: true}); got != dispatchHandled {
		t.Fatalf("mismatched kind not handled: %v", got)
	}
	if client.worldState.raidRecruitment != nil {
		t.Fatal("mismatched kind created a team")
	}
	frames := walkServerFrames(t, conn.Bytes())
	if len(frames) != 1 || frames[0].kind != 1 || frames[0].id != 656 || frames[0].payload[0] != 0 || binary.LittleEndian.Uint16(frames[0].payload[1:]) != 19 {
		t.Fatalf("refusal frame wrong: %+v", frames)
	}
	if (*events)[0]["kind"] != "raid_entry_refused" {
		t.Fatalf("refusal event missing: %+v", *events)
	}
	// A malformed body never becomes a guessed ACK.
	conn.Reset()
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 656}, plaintext: []byte{13}, verified: true}); got != dispatchHandled {
		t.Fatalf("short create not handled: %v", got)
	}
	frames = walkServerFrames(t, conn.Bytes())
	if len(frames) != 1 || frames[0].id != 656 || frames[0].payload[0] != 0 {
		t.Fatalf("short create answered wrongly: %+v", frames)
	}
}

func TestRaidEntranceDelezieModeUsesSourceBinding(t *testing.T) {
	entry := delezieModeEntryFixture(t)
	client, conn, _ := raidEntranceTestClient(t, 112, entry)
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 656}, plaintext: raidCreateRequest115(t, 14, "狄瑞吉", [6]byte{0, 0, 0, 0, 1}), verified: true}); got != dispatchHandled {
		t.Fatalf("hard-mode create not handled: %v", got)
	}
	if client.worldState.raidRecruitment == nil {
		t.Fatal("channel 112 hard-mode create refused")
	}
	if channel := byte(client.worldState.raidRecruitment.ID >> 16); channel != 112 {
		t.Fatalf("team id channel byte %d", channel)
	}
	// Release the owned room so the next attempt is judged on its mode, not on
	// the previous ownership.
	client.worldState.raidRecruitment, client.worldState.raidWaiting = nil, false
	client.worldState.state.Position = client.worldState.raidOrigin
	// Single mode is not declared by channel 112; normal rules must not replace it.
	conn.Reset()
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 656}, plaintext: raidCreateRequest115(t, 14, "狄瑞吉", [6]byte{0, 0, 0, 0, 2}), verified: true}); got != dispatchHandled {
		t.Fatalf("single-mode attempt not handled: %v", got)
	}
	frames := walkServerFrames(t, conn.Bytes())
	if len(frames) != 1 || frames[0].id != 656 || frames[0].payload[0] != 0 {
		t.Fatalf("undeclared mode accepted: %+v", frames)
	}
	// Channel 120 declares single/match instead.
	client.worldState.channelType = 120
	client.channel = 120
	client.channelTypes = map[uint32]uint32{120: 120}
	client.raidEntrances = map[uint32]catalog.RaidEntrance{120: entry}
	conn.Reset()
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 656}, plaintext: raidCreateRequest115(t, 14, "狄瑞吉", [6]byte{0, 0, 0, 0, 2}), verified: true}); got != dispatchHandled {
		t.Fatalf("single-mode create on 120 not handled: %v", got)
	}
	if client.worldState.raidRecruitment == nil || client.worldState.raidRecruitment.Create.Options[4] != 2 {
		t.Fatal("single-mode create on channel 120 refused")
	}
}

func TestRaidEntranceInfoAssignmentAndLeave(t *testing.T) {
	entry := raidEntranceEntryFixture()
	client, conn, _ := raidEntranceTestClient(t, 111, entry)
	w := client.worldState
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 656}, plaintext: raidCreateRequest115(t, 13, "雾岚", [6]byte{}), verified: true}); got != dispatchHandled {
		t.Fatalf("create not handled: %v", got)
	}
	teamID := w.raidRecruitment.ID
	// CMD661 assigns the owning leader to a formation slot.
	assign := make([]byte, 12)
	binary.LittleEndian.PutUint32(assign[4:], uint32(w.role.WireID))
	binary.LittleEndian.PutUint32(assign[8:], 2)
	conn.Reset()
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 661}, plaintext: assign, verified: true}); got != dispatchHandled {
		t.Fatalf("assignment not handled: %v", got)
	}
	if w.raidRecruitment.MemberPosition != 2 {
		t.Fatalf("assignment position %d", w.raidRecruitment.MemberPosition)
	}
	frames := walkServerFrames(t, conn.Bytes())
	if ids := sentFrameIDs(frames); len(ids) != 2 || ids[0] != 578 || ids[1] != 661 {
		t.Fatalf("assignment sequence %v", ids)
	}
	// Out-of-formation position is refused.
	bad := make([]byte, 12)
	binary.LittleEndian.PutUint32(bad[4:], uint32(w.role.WireID))
	binary.LittleEndian.PutUint32(bad[8:], 9)
	conn.Reset()
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 661}, plaintext: bad, verified: true}); got != dispatchHandled {
		t.Fatalf("invalid assignment not handled: %v", got)
	}
	frames = walkServerFrames(t, conn.Bytes())
	if len(frames) != 1 || frames[0].id != 661 || frames[0].payload[0] != 0 {
		t.Fatalf("out-of-formation assignment accepted: %+v", frames)
	}
	// CMD1353 mode1 returns the owned member record plus the manager stamp.
	info := make([]byte, 5)
	info[0] = 1
	binary.LittleEndian.PutUint32(info[1:], teamID)
	conn.Reset()
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 1353}, plaintext: info, verified: true}); got != dispatchHandled {
		t.Fatalf("info not handled: %v", got)
	}
	frames = walkServerFrames(t, conn.Bytes())
	if ids := sentFrameIDs(frames); len(ids) != 2 || ids[0] != 1353 || ids[1] != 1220 {
		t.Fatalf("info sequence %v", ids)
	}
	if len(frames[1].payload) < 1 || frames[1].payload[0] != 0 {
		t.Fatalf("manager stamp wrong: %x", frames[1].payload)
	}
	// Unknown team id is refused, not answered with our own record.
	foreign := make([]byte, 5)
	foreign[0] = 1
	binary.LittleEndian.PutUint32(foreign[1:], teamID+1)
	conn.Reset()
	client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 1353}, plaintext: foreign, verified: true})
	frames = walkServerFrames(t, conn.Bytes())
	if len(frames) != 1 || frames[0].id != 1353 || frames[0].payload[0] != 0 {
		t.Fatalf("foreign team info answered: %+v", frames)
	}
	// CMD657 restores the pre-create position and clears ownership.
	conn.Reset()
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 657}, plaintext: []byte{2, 0}, verified: true}); got != dispatchHandled {
		t.Fatalf("leave not handled: %v", got)
	}
	if w.raidRecruitment != nil || w.raidWaiting {
		t.Fatal("leave kept the owned team")
	}
	if w.state.Position.Town != 500 || w.state.Position.Area != 0 || w.state.Position.X != 100 || w.state.Position.Y != 100 {
		t.Fatalf("leave did not restore origin: %+v", w.state.Position)
	}
	frames = walkServerFrames(t, conn.Bytes())
	if ids := sentFrameIDs(frames); len(ids) != 4 || ids[0] != 657 || ids[1] != 23 || ids[2] != 24 || ids[3] != 577 {
		t.Fatalf("leave sequence %v", ids)
	}
	if frames[0].kind != 1 || frames[0].payload[0] != 1 || frames[0].payload[1] != 0 {
		t.Fatalf("leave ack wrong: %x", frames[0].payload)
	}
	// Leaving again has nothing to release and is refused.
	conn.Reset()
	client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 657}, plaintext: []byte{2, 0}, verified: true})
	frames = walkServerFrames(t, conn.Bytes())
	if len(frames) != 1 || frames[0].id != 657 || frames[0].payload[0] != 0 {
		t.Fatalf("second leave answered as success: %+v", frames)
	}
}

func TestRaidEntranceStartStaysBlocked(t *testing.T) {
	entry := raidEntranceEntryFixture()
	client, conn, events := raidEntranceTestClient(t, 111, entry)
	// Start before create is refused without touching the phase machinery.
	vote := make([]byte, 18)
	binary.LittleEndian.PutUint32(vote[14:], 1)
	conn.Reset()
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 2089}, plaintext: vote, verified: true}); got != dispatchHandled {
		t.Fatalf("start without a team not handled: %v", got)
	}
	frames := walkServerFrames(t, conn.Bytes())
	if len(frames) != 1 || frames[0].id != 2089 || frames[0].payload[0] != 0 {
		t.Fatalf("start without team answered: %+v", frames)
	}
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 656}, plaintext: raidCreateRequest115(t, 13, "雾岚", [6]byte{}), verified: true}); got != dispatchHandled {
		t.Fatalf("create not handled: %v", got)
	}
	*events = nil
	conn.Reset()
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 2089}, plaintext: vote, verified: true}); got != dispatchHandled {
		t.Fatalf("owned start not handled: %v", got)
	}
	frames = walkServerFrames(t, conn.Bytes())
	// Refusal first, then the native text dialog (NOTI488/UI2875) that states
	// the boundary; the refusal code alone is silent in the raid UI.
	if len(frames) != 2 || frames[0].id != 2089 || frames[0].payload[0] != 0 || frames[1].id != 488 || frames[1].payload[0] != 0 {
		t.Fatalf("start was not refused with visible notice: %+v", frames)
	}
	blocked := false
	for _, event := range *events {
		if event["kind"] == "raid_start_blocked" {
			blocked = true
			if event["id"] != uint16(2089) || event["raid_id"] != client.worldState.raidRecruitment.ID {
				t.Fatalf("start-blocked event wrong: %+v", event)
			}
		}
	}
	if !blocked {
		t.Fatal("raid_start_blocked event missing")
	}
	// CMD658 is refused on the same terms.
	conn.Reset()
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 658}, plaintext: nil, verified: true}); got != dispatchHandled {
		t.Fatalf("CMD658 not handled: %v", got)
	}
	frames = walkServerFrames(t, conn.Bytes())
	if len(frames) != 2 || frames[0].id != 658 || frames[0].payload[0] != 0 || frames[1].id != 488 || frames[1].payload[0] != 0 {
		t.Fatalf("CMD658 not refused with visible notice: %+v", frames)
	}
}

func TestRaidEntranceEntryCostAndControl(t *testing.T) {
	entry := raidEntranceEntryFixture()
	client, conn, _ := raidEntranceTestClient(t, 111, entry)
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 650}, plaintext: []byte{0}, verified: true}); got != dispatchHandled {
		t.Fatalf("entry cost not handled: %v", got)
	}
	frames := walkServerFrames(t, conn.Bytes())
	if ids := sentFrameIDs(frames); len(ids) != 2 || ids[0] != 585 || ids[1] != 650 {
		t.Fatalf("entry cost sequence %v", ids)
	}
	if len(frames[0].payload) < 4 || binary.LittleEndian.Uint32(frames[0].payload) != 0 || frames[1].payload[0] != 1 {
		t.Fatalf("entry cost payloads %x / %x", frames[0].payload, frames[1].payload)
	}
	conn.Reset()
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 2121}, plaintext: []byte{1}, verified: true}); got != dispatchHandled {
		t.Fatalf("update control not handled: %v", got)
	}
	frames = walkServerFrames(t, conn.Bytes())
	if len(frames) != 1 || frames[0].id != 2121 || len(frames[0].payload) < 1 || frames[0].payload[0] != 1 {
		t.Fatalf("update control ack %+v", frames)
	}
	// Control padding must be zero; a polluted body is refused.
	conn.Reset()
	client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 2121}, plaintext: []byte{1, 9}, verified: true})
	frames = walkServerFrames(t, conn.Bytes())
	if len(frames) != 1 || frames[0].payload[0] != 0 {
		t.Fatalf("padded control accepted: %+v", frames)
	}
}

func TestRaidWaitingAreaKeepsSourceMovementAndLocksTheTown(t *testing.T) {
	w := &worldSession{raidWaiting: true, raidRecruitment: &protocol.RaidRecruitment{ID: 1},
		state: database.WorldState{Position: database.WorldPosition{Town: 225, Area: 2}}}
	if err := w.authorizeRaidArea(protocol.AreaChangeRequest{Town: 225, Area: 2}); err != nil {
		t.Fatalf("same waiting area refused: %v", err)
	}
	// The INS 战况图 is a different area of the same town. The PVF declares the
	// edge (town 225 area 2 has a portal to area 1, and 186/2, 205/2, 228/2 do
	// the same for their raids), so this gate must not be the one that refuses
	// it — that refusal is what made 雾神 "按ins打不开战况图，无法进图". The
	// ordinary portal authorization still decides the edge itself.
	if err := w.authorizeRaidArea(protocol.AreaChangeRequest{Town: 225, Area: 1}); err != nil {
		t.Fatalf("战况图 area of the owned raid town refused by the raid gate: %v", err)
	}
	// Leaving the raid town is still the raid's own door: only CMD657 takes the
	// leader back to the pre-create position.
	if err := w.authorizeRaidArea(protocol.AreaChangeRequest{Town: 38, Area: 0}); err == nil {
		t.Fatal("owned waiting room allowed leaving the raid town")
	}
	w.raidWaiting = false
	w.raidRecruitment = nil
	if err := w.authorizeRaidArea(protocol.AreaChangeRequest{Town: 225, Area: 0}); err != nil {
		t.Fatalf("free movement refused without an owned raid: %v", err)
	}
}

// raidManagerBody writes the native CMD661 body: action, member wire id and the
// operand, as the client writer chain 0x146d746e0/0x146d75ce0/0x146d75af0 emits
// it (12 logical bytes, and the live frames carry the 16-byte aligned form).
func raidManagerBody(action, actor, operand uint32) []byte {
	p := make([]byte, 16)
	binary.LittleEndian.PutUint32(p[0:4], action)
	binary.LittleEndian.PutUint32(p[4:8], actor)
	binary.LittleEndian.PutUint32(p[8:12], operand)
	return p
}

// TestRaidEntranceFormationSlotAnswersLikeTheNativeClient covers the 2026-11-05
// 反馈「雾岚防御战攻坚战不能编队」: the 攻坚队 队伍编制 window sends CMD661
// action 2 with the slot 10*group+1+index, and the gateway used to refuse it,
// which the raid window shows as no reaction at all.
func TestRaidEntranceFormationSlotAnswersLikeTheNativeClient(t *testing.T) {
	entry := raidEntranceEntryFixture() // MemberMax 8, town 225 area 2
	client, conn, events := raidEntranceTestClient(t, 111, entry)
	body := raidCreateRequest115(t, 13, "雾岚攻坚队", [6]byte{})
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 656}, plaintext: body, verified: true}); got != dispatchHandled {
		t.Fatalf("create not handled: %v", got)
	}
	*events = nil
	conn.Reset()

	// The two live bodies of that session: slot 11 (group 0) and slot 21 (group 1).
	for _, slot := range []uint32{11, 21} {
		if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 661}, plaintext: raidManagerBody(2, 3, slot), verified: true}); got != dispatchHandled {
			t.Fatalf("formation slot %d not handled: %v", slot, got)
		}
		frames := walkServerFrames(t, conn.Bytes())
		conn.Reset()
		// The native answer consumer 0x144CDA490 reads no body byte and only
		// tests the success flag, so the reply is the plain CMD661 ack.
		if len(frames) != 1 || frames[0].id != 661 || frames[0].payload[0] != 1 {
			t.Fatalf("formation slot %d answered %+v", slot, frames)
		}
	}
	var recorded []map[string]any
	for _, event := range *events {
		if event["kind"] == "raid_formation_slot_assigned" {
			recorded = append(recorded, event)
		}
	}
	if len(recorded) != 2 || recorded[0]["group"] != uint8(1) || recorded[1]["group"] != uint8(2) {
		t.Fatalf("formation events: %+v", recorded)
	}

	// A slot outside the native 10*group+1+index family stays refused rather
	// than being accepted as a free number.
	for _, bad := range []uint32{15, 5, 0, 100} {
		if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 661}, plaintext: raidManagerBody(2, 3, bad), verified: true}); got != dispatchHandled {
			t.Fatalf("formation slot %d not handled: %v", bad, got)
		}
		frames := walkServerFrames(t, conn.Bytes())
		conn.Reset()
		if len(frames) != 1 || frames[0].id != 661 || frames[0].payload[0] != 0 {
			t.Fatalf("formation slot %d accepted without refusal: %+v", bad, frames)
		}
	}
	// Group 2 is inside the native family, so it is answered even for the
	// 8-member 雾岚 source: no proven rule maps a group onto that limit, and
	// the live client of this very channel uses group 1.
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 661}, plaintext: raidManagerBody(2, 3, 31), verified: true}); got != dispatchHandled {
		t.Fatalf("group 2 slot not handled: %v", got)
	}
	frames := walkServerFrames(t, conn.Bytes())
	if len(frames) != 1 || frames[0].payload[0] != 1 {
		t.Fatalf("group 2 slot refused: %+v", frames)
	}
	// The leader record is untouched: the formation choice is not a position.
	if client.worldState.raidRecruitment.MemberPosition != 0 {
		t.Fatalf("formation slot leaked into the leader position: %d", client.worldState.raidRecruitment.MemberPosition)
	}
}
