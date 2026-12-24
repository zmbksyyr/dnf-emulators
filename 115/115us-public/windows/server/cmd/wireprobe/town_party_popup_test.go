// [115US-NEW:town-party] 二开新增（上游基线无此文件）
package main

import (
	"dfolan/internal/character"
	"dfolan/internal/database"
	"dfolan/internal/game/wire"
	"encoding/binary"
	"testing"
	"time"
)

// popupFixture 在真人组队夹具上打开 DFO_PARTY_INVITE_POPUP，并给被邀请者 pB
// 配一条自己的连接：弹窗的 CMD11 必须由被邀请者自己的 dispatch 送出，而接受
// 之后的建队只能落在邀请者 pA 的 partyTasks 上。
type popupFixture struct {
	f       *realPartyFixture
	invitee *gameConnection
}

// newPopupInviteeConnection 造一条以 peer 身份应答的连接；popup 决定它自己是否
// 处在弹窗流程里（弹窗分支由应答者连接的配置开关门控）。
func newPopupInviteeConnection(f *realPartyFixture, peer *lanPeer, roleID int64, actor uint16, popup bool) (*gameConnection, *recordingConnection) {
	c, out, _ := newDispatchTestClient()
	c.gatewayRuntime.config.PartyInvitePopup = popup
	c.hub = f.hub
	c.peer = "127.0.0.1:32000"
	c.selectedCharacterID = roleID
	c.worldState = &worldSession{
		hub: f.hub, peer: peer, account: 12,
		characters: &character.Service{ChannelContext: [2]byte{3, 86}},
		role:       database.Character{ID: roleID, AccountID: 12, WireID: actor},
	}
	return c, out
}

func popupRealPartyFixture(t *testing.T) *popupFixture {
	t.Helper()
	f := newRealPartyFixture(t)
	f.c.gatewayRuntime.config.PartyInvitePopup = true
	f.pA.partyTasks = make(chan func(*gameConnection), 16)
	f.pB.partyTasks = make(chan func(*gameConnection), 16)
	invitee, _ := newPopupInviteeConnection(f, f.pB, 5, 8, true)
	t.Cleanup(func() {
		f.fleet.mu.Lock()
		defer f.fleet.mu.Unlock()
		for _, p := range f.fleet.parties {
			f.fleet.dissolveLocked(p, false)
		}
	})
	return &popupFixture{f: f, invitee: invitee}
}

// popupInvite runs the inviter's CMD10 and returns the frames both sides got.
func (p *popupFixture) invite(t *testing.T) ([]realFrame, []realFrame) {
	t.Helper()
	p.f.out.Reset()
	p.f.bOut.Reset()
	if p.f.c.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 10}, plaintext: realInvite(8), verified: true}) != dispatchHandled {
		t.Fatal("popup invite not handled")
	}
	return walkServerFrames(t, p.f.out.Bytes()), walkServerFrames(t, p.f.bOut.Bytes())
}

func (p *popupFixture) answer(t *testing.T, actor uint16, action, flag byte) dispatchAction {
	t.Helper()
	return p.invitee.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 11}, plaintext: popupResponse(actor, action, flag), verified: true})
}

func TestRealTownPartyPopupInviteWaitsForAccept(t *testing.T) {
	p := popupRealPartyFixture(t)
	f := p.f
	aFrames, bFrames := p.invite(t)
	// 邀请者只得到 ACK10 成功：名册必须等对方点头，否则又回到「无弹窗直接入队」。
	if len(aFrames) != 1 || aFrames[0].kind != 1 || aFrames[0].id != 10 || aFrames[0].payload[0] != 1 {
		t.Fatalf("inviter must only get ACK10 %+v", aFrames)
	}
	if len(bFrames) != 1 || bFrames[0].kind != 0 || bFrames[0].id != 7 {
		t.Fatalf("invitee must get one NOTI7 %+v", bFrames)
	}
	notice := bFrames[0].payload
	if len(notice) != 56 {
		t.Fatalf("invite notice length %d", len(notice))
	}
	// 前 14B = 邀请者 actor(3) 的两份 7B 前缀；正文 +2 的 subcode 必须为 0。
	prefix := []byte{3, 0, 0, 0, 0, 0, 0}
	if string(notice[:7]) != string(prefix) || string(notice[7:14]) != string(prefix) || notice[2] != 0 {
		t.Fatalf("inviter prefixes wrong: %x / %x subcode %d", notice[:7], notice[7:14], notice[2])
	}
	// 正文 +36 是自动接受键：非零会被被邀请者本地待应答向量命中，弹窗就不出现。
	if binary.LittleEndian.Uint32(notice[32:40]) != 0 {
		t.Fatalf("auto-accept key must stay zero: %x", notice[32:40])
	}
	if f.fleet.parties[f.pA] != nil || f.fleet.membership[f.pA] != nil || f.fleet.membership[f.pB] != nil {
		t.Fatal("popup invite formed a party before the answer")
	}
	pending := f.fleet.pending[f.pA.actorID]
	if pending == nil || pending.inviteeActor != f.pB.actorID || time.Since(pending.createdAt) > time.Minute {
		t.Fatalf("pending invite wrong: %+v", pending)
	}

	// 接受：只排队到邀请者自己的连接，被邀请者协程不得建队。
	f.out.Reset()
	f.bOut.Reset()
	if p.answer(t, f.pA.actorID, 10, 0) != dispatchHandled {
		t.Fatal("popup accept not handled")
	}
	if len(f.fleet.pending) != 0 {
		t.Fatal("pending invite survived the answer")
	}
	if f.fleet.parties[f.pA] != nil {
		t.Fatal("party formed on the invitee goroutine")
	}
	if len(f.pA.partyTasks) != 1 {
		t.Fatalf("accept did not queue an inviter task: %d", len(f.pA.partyTasks))
	}
	(<-f.pA.partyTasks)(f.c)

	party := f.fleet.parties[f.pA]
	if party == nil || f.fleet.membership[f.pA] != party || f.fleet.membership[f.pB] != party || len(party.members) != 2 {
		t.Fatalf("accept did not form the party: %+v", party)
	}
	aFrames = walkServerFrames(t, f.out.Bytes())
	if len(aFrames) != 3 || aFrames[0].id != 11 || aFrames[1].id != 9 || aFrames[2].id != 153 {
		t.Fatalf("inviter must get endpoints, roster and vitals without a second ACK10 %+v", aFrames)
	}
	bFrames = walkServerFrames(t, f.bOut.Bytes())
	if len(bFrames) != 3 || bFrames[0].id != 11 || bFrames[1].id != 9 || bFrames[2].id != 153 {
		t.Fatalf("invitee must get endpoints, roster and vitals %+v", bFrames)
	}
	if binary.LittleEndian.Uint16(bFrames[1].payload[71:]) != f.pA.actorID || binary.LittleEndian.Uint16(bFrames[1].payload[88:]) != f.pB.actorID {
		t.Fatalf("invitee roster wrong %x", bFrames[1].payload)
	}
}

func TestRealTownPartyPopupDeclineAndStaleAnswers(t *testing.T) {
	p := popupRealPartyFixture(t)
	f := p.f
	p.invite(t)
	// 拒绝按钮（action0）：丢弃 pending，不建队，也不给邀请者补任何不可证的回执。
	if p.answer(t, f.pA.actorID, 0, 0) != dispatchHandled {
		t.Fatal("decline not handled")
	}
	if len(f.fleet.pending) != 0 || f.fleet.parties[f.pA] != nil || len(f.pA.partyTasks) != 0 {
		t.Fatal("decline left a pending invite or a party")
	}
	// 没有 pending 时这条 CMD11 不属于本流程：必须让路给旧链路。
	if got := p.answer(t, f.pA.actorID, 10, 0); got != dispatchNext {
		t.Fatalf("answer without a pending invite: %v", got)
	}
	// 过期的 pending 已被 pruneLocked 丢掉，这条接受原样让路，不建队。
	p.invite(t)
	f.fleet.pending[f.pA.actorID].createdAt = time.Now().Add(-3 * time.Minute)
	if got := p.answer(t, f.pA.actorID, 10, 0); got != dispatchNext {
		t.Fatalf("expired invite: %v", got)
	}
	if len(f.pA.partyTasks) != 0 || f.fleet.parties[f.pA] != nil || len(f.fleet.pending) != 0 {
		t.Fatal("expired invite still formed a party")
	}
	// 第三方冒充被邀请者应答：邀请者 actor 对得上、应答者不对，必须原样让路。
	p.invite(t)
	impostor := &lanPeer{actorID: 21, roleID: 9, info: []byte{0, 1, 0, 3, 86}, nativeReady: true, udpKey: 0x44444444, send: func(byte, uint16, []byte) error { return nil }}
	f.hub.add(impostor)
	f.hub.publish(impostor, 1, 38, 0, 520, 200, false)
	spy, _ := newPopupInviteeConnection(f, impostor, 9, 21, true)
	if got := spy.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 11}, plaintext: popupResponse(f.pA.actorID, 10, 0), verified: true}); got != dispatchNext {
		t.Fatalf("wrong responder took over the invite: %v", got)
	}
	if len(f.pA.partyTasks) != 0 {
		t.Fatal("wrong responder queued an inviter task")
	}
}

func TestRealTownPartyPopupFlagOffKeepsDirectJoin(t *testing.T) {
	f := newRealPartyFixture(t)
	// 默认关（夹具没碰开关）：与已交付的 1026 候选同一条直入路径。
	f.out.Reset()
	f.bOut.Reset()
	if f.c.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 10}, plaintext: realInvite(8), verified: true}) != dispatchHandled {
		t.Fatal("legacy invite not handled")
	}
	if party := f.fleet.parties[f.pA]; party == nil || f.fleet.membership[f.pB] != party {
		t.Fatal("flag off must keep the direct join")
	}
	if frames := walkServerFrames(t, f.bOut.Bytes()); len(frames) == 0 || frames[0].id == 7 {
		t.Fatalf("flag off sent an invite popup %+v", frames)
	}
	// 开关关时 CMD11 完全不进弹窗分支。
	off, _ := newPopupInviteeConnection(f, f.pB, 5, 8, false)
	if got := off.dispatchRealParty(&clientRequest{frame: wire.Frame{Type: 1, ID: 11}, plaintext: popupResponse(f.pA.actorID, 10, 0), verified: true}); got != dispatchNext {
		t.Fatalf("flag off routed CMD11 into the popup flow: %v", got)
	}
	if len(f.fleet.pending) != 0 {
		t.Fatal("flag off parked a pending invite")
	}
	t.Cleanup(func() {
		f.fleet.mu.Lock()
		defer f.fleet.mu.Unlock()
		for _, q := range f.fleet.parties {
			f.fleet.dissolveLocked(q, false)
		}
	})
}

// popupResponse builds a CMD11 body [u16 actor, u8 action, u8 flag].
func popupResponse(actor uint16, action, flag byte) []byte {
	p := make([]byte, 4)
	binary.LittleEndian.PutUint16(p, actor)
	p[2], p[3] = action, flag
	return p
}
