// [115US-NEW:town-party] 二开新增（上游基线无此文件）
package main

import (
	"dfolan/internal/game/protocol"
	"encoding/binary"
	"fmt"
	"net"
	"sync"
	"time"
)

// Real-player town parties reuse the verified robot party transport as a
// server-side relay: every member owns one townRobotTransport whose sockets
// impersonate the other members. A member's client sends its native UDP to
// the "other" endpoints announced in its own NOTI11, the datagrams arrive at
// this server, and the existing handshake (kind0→kind1, kind4 reflection)
// plus CMD2116 reports complete each transport's NOTI2373 proof exactly the
// way the robot flow does, while mapping socket indexes to the real roster's
// global seats. Each player can be a member as well as a captain.
//
// Lock order is fleet.mu then hub.mu, matching the robot fleet. lanHub.depart
// deliberately never touches this fleet (that would invert the order).
// Connection teardown removes membership after releasing the hub lock;
// dispatchRealParty also prunes stale peers as a fallback.

type townParty struct {
	id         uint16
	identity   [2]byte
	owner      *lanPeer
	members    []*lanPeer // 含 owner，≤4
	transports map[*lanPeer]*townRobotTransport
	run        *realPartyDungeon // guarded by fleet.mu
}

type townPartyFleet struct {
	mu          sync.Mutex
	hub         *lanHub
	parties     map[*lanPeer]*townParty // owner 键
	membership  map[*lanPeer]*townParty // 成员键（正反向索引）
	pending     map[uint16]*pendingPartyInvite
	nextPartyID uint16
}

// pendingPartyInvite 是 DFO_PARTY_INVITE_POPUP 弹窗确认流的服务端半边：邀请者的
// CMD10 被换成打开被邀请者原生弹窗的 56B NOTI7，建队推迟到被邀请者回 CMD11
// action10（接受）。map 键 = 邀请者 actor（原生弹窗回调 sub_1469ACC30 就是拿弹窗里
// 缓存的邀请者编址回包）。取证见
// docs/protocol/party-invite-popup-forensics-20261026.md。
type pendingPartyInvite struct {
	inviteeActor uint16
	createdAt    time.Time
}

// realPartyPlan 是一次通过全部判据的真人邀请的建队输入。接受弹窗后的建队必须
// 在邀请者自己的协程上重新取一遍（peer 的 udpKey/IP 可能已变，会话状态也可能
// 已变），所以计划只在当前协程内使用，绝不跨连接保存。
type realPartyPlan struct {
	party        *townParty
	target       *lanPeer
	inviteeActor uint16
	identity     [2]byte
	selfKey      uint32
	selfIP       [4]byte
	targetKey    uint32
	targetIP     [4]byte
	ackInvite    bool
	reject       func(string) dispatchAction
}

// realPartySceneIdentity reads the validated mode-0 introduction envelope of
// a real player's peer - the same bytes townRobotSceneIdentity reads for a
// robot, without the robot gate. Both peers of a visible pair share the
// channel context, so the inviter's own bytes name the party identity.
func realPartySceneIdentity(p *lanPeer) ([2]byte, bool) {
	if p == nil || len(p.info) < 5 || p.info[0] != 0 || p.info[1] != 1 || p.info[2] != 0 {
		return [2]byte{}, false
	}
	return [2]byte{p.info[3], p.info[4]}, true
}

// legionStandbyPartyScene 放行末世录待机区（频道 Type 119 的专属城镇）里的
// 真人邀请。待机区是频道独占城镇，channelWorldIsolated 与 specialTowns 都为
// 真，但玩家在那里发的仍是同一套普通队伍命令（CMD10 邀请 + CMD12 建队 +
// CMD13 离队）：云日志 launch_20261026_013324 在 04:38:39Z 同帧记录了双方
// {channel:119, town:239, private:false} 的 player_context_sent 与紧随其后
// 的 town_real_party_rejected "ordinary public town required"，客户端把它渲染
// 成「对方已退出游戏 / 队伍已解散」，即反馈单里的「启示录无法组队」。
// 只放行当前频道自己的专属城镇，同频道上下文、非私有区域、无进行中副本等
// 原判据一律保留；其它隔离城镇与 raid 频道的结论不变。
func (client *gameConnection) legionStandbyPartyScene(w *worldSession) bool {
	if w == nil || w.channelType != apocalypseChannelType || client.gatewayRuntime == nil || w.privateArea(w.state.Position) {
		return false
	}
	area, ok := client.gatewayRuntime.channelTowns[w.channelType]
	return ok && w.state.Position.Town == area.TownID
}

// inRealPartyMembership 报告该会话当前是不是真人城镇队伍的在册成员（只读，不改状态）。
// 待机区「创建队伍」用它拦住会覆盖共享名册的单人 bootstrap 应答。
func inRealPartyMembership(w *worldSession) bool {
	if w == nil || w.hub == nil || w.hub.townParties == nil || w.peer == nil {
		return false
	}
	f := w.hub.townParties
	f.mu.Lock()
	defer f.mu.Unlock()
	return f.membership[w.peer] != nil
}

// noteRealPartyNativeIdentity runs on the member's own connection right after
// the peer joins the hub: it freezes this connection's native UDP key and the
// server-side advertise IP into the peer, so an inviter's dispatch - running
// on another goroutine - can build the member's transport without ever
// reaching into the member's connection object.
func (client *gameConnection) noteRealPartyNativeIdentity(p *lanPeer) {
	if client.hub == nil || p == nil || p.robot {
		return
	}
	key, e := client.townRobotNativeKey()
	if e != nil {
		client.event(map[string]any{"kind": "town_real_party_native_unavailable", "error": e.Error(), "attempt": "3/3"})
		return
	}
	var ip [4]byte
	// 优先用 -advertise-host 解析出的对外地址：云服务器 NAT 模式网卡是内网
	// IP，LocalAddr 公告给外网队员必不可达（2026-10-21 排查实雷）。零值
	// （单机/未配置）回退旧的 LocalAddr 行为，单机路径不变。
	if client.gatewayRuntime != nil && client.gatewayRuntime.advertiseGameIP != ([4]byte{}) {
		ip = client.gatewayRuntime.advertiseGameIP
	} else if addr, ok := client.output.conn.LocalAddr().(*net.TCPAddr); ok {
		if v := addr.IP.To4(); v != nil {
			copy(ip[:], v)
		}
	}
	client.hub.mu.Lock()
	p.udpKey, p.nativeReady, p.advertiseIP = key, true, ip
	client.hub.mu.Unlock()
	client.event(map[string]any{"kind": "town_real_party_native_ready", "actor": p.actorID, "advertise_ip": net.IP(ip[:]).String(), "attempt": "3/3"})
}

// captureRealPartyUDPReport stores the client's CMD2 (SET_UDP_IP_PORT) report.
// The relay-style virtual direct connection never consumes these values; they
// are diagnostics and the groundwork for any future P2P attempt. No station
// handled CMD2 before, so claiming the frame here cannot change other routes.
func (client *gameConnection) captureRealPartyUDPReport(q *clientRequest) dispatchAction {
	w := client.worldState
	p := q.plaintext
	if w == nil || w.peer == nil || len(p) < 15 || p[0] != 5 {
		return dispatchNext
	}
	var lan, wan [4]byte
	copy(lan[:], p[1:5])
	copy(wan[:], p[5:9])
	port := binary.BigEndian.Uint16(p[9:11])
	client.hub.mu.Lock()
	w.peer.cmd2LanIP, w.peer.cmd2WanIP, w.peer.cmd2Port, w.peer.cmd2Seen = lan, wan, port, true
	client.hub.mu.Unlock()
	client.event(map[string]any{"kind": "town_real_party_udp_report", "lan": net.IP(lan[:]).String(), "wan": net.IP(wan[:]).String(), "port": port, "attempt": "3/3"})
	return dispatchHandled
}

func (client *gameConnection) dispatchRealParty(q *clientRequest) dispatchAction {
	if client.hub == nil || client.hub.townParties == nil {
		return dispatchNext
	}
	if q.frame.ID == 2 {
		return client.captureRealPartyUDPReport(q)
	}
	invite := q.frame.ID == 10 && len(q.plaintext) >= 3 && q.plaintext[2] == 0
	response := q.frame.ID == 11 && client.gatewayRuntime != nil && client.gatewayRuntime.config.PartyInvitePopup
	leave := q.frame.ID == 13
	kick := q.frame.ID == 14
	connectionCheck := q.frame.ID == 2116
	if !invite && !response && !leave && !kick && !connectionCheck {
		return dispatchNext
	}
	w := client.worldState
	if !q.verified || !client.bootstrapped || w == nil || w.peer == nil || client.selectedCharacterID == 0 || w.role.ID != client.selectedCharacterID || w.role.AccountID != w.account || w.peer.roleID != w.role.ID {
		return dispatchHandled
	}
	f := client.hub.townParties
	f.mu.Lock()
	defer f.mu.Unlock()
	// Fallback for peers removed from the hub without connection teardown.
	f.pruneLocked()
	if connectionCheck {
		party := f.membership[w.peer]
		if party == nil {
			return dispatchNext
		}
		t := party.transports[w.peer]
		if t == nil {
			return dispatchHandled
		}
		r, e := protocol.DecodePartyConnectionCheck115(q.plaintext)
		if e != nil {
			return dispatchHandled
		}
		if e = t.check(r); e != nil {
			return dispatchClose
		}
		return dispatchHandled
	}
	if response {
		return f.dispatchPartyPopupResponse(client, w, q.plaintext)
	}
	if leave {
		party := f.membership[w.peer]
		if party == nil {
			return dispatchNext
		}
		if protocol.DecodeOrdinaryPartyLeave115(q.plaintext) != nil || w.activeDungeon != nil || w.selectingDungeon {
			return dispatchHandled
		}
		return f.memberLeaves(client, w, party)
	}
	if kick {
		party := f.membership[w.peer]
		if party == nil || party.owner != w.peer {
			return dispatchNext
		}
		slot, err := protocol.DecodeOrdinaryPartyKick115(q.plaintext)
		if err != nil || int(slot) >= len(party.members) || w.activeDungeon != nil || w.selectingDungeon {
			return dispatchHandled
		}
		return f.ownerKicks(client, w, party, slot)
	}
	r, err := protocol.DecodeOrdinaryPartyInvite115(q.plaintext)
	if err != nil {
		return dispatchHandled
	}
	plan, action, planned := f.planRealPartyInvite(client, w, r.Actor, true)
	if !planned {
		return action
	}
	// Popup-confirm flow (DFO_PARTY_INVITE_POPUP): a fresh invite converts the
	// CMD10 into the 56-byte NOTI7 that opens the invitee's native popup, and
	// formation waits for their CMD11 action10. Re-inviting an existing
	// member keeps the immediate path so a mistaken click cannot strand the
	// inviter waiting for a popup the other side does not show.
	if client.gatewayRuntime != nil && client.gatewayRuntime.config.PartyInvitePopup {
		return f.openPartyPopup(client, w, plan, q.plaintext)
	}
	return f.formRealPartyLocked(client, w, plan)
}

// planRealPartyInvite 汇总一次真人邀请通过全部建队判据后所需的全部输入。
// 邀请（CMD10）和弹窗接受（CMD11 action10 在邀请者自身协程上重放）共用同一套
// 判据：弹窗窗口里对方换城、进本、被别的队占了，都必须在真正建队前再判一次。
// 调用者持有 f.mu，且必须在邀请者自己的连接协程上调用。
// answeringCMD10 表示这次规划正在直接应答一条 CMD10（旧直入流）：目标不是可见
// 真人时把帧让给机器人站（dispatchNext），判据不过要回 ACK10 失败，通过了也要
// 回 ACK10 成功。弹窗接受阶段这条请求早就 ACK 过了，三条补帧都必须跳过。
func (f *townPartyFleet) planRealPartyInvite(client *gameConnection, w *worldSession, inviteeActor uint16, answeringCMD10 bool) (realPartyPlan, dispatchAction, bool) {
	transfer := dispatchHandled
	if answeringCMD10 {
		transfer = dispatchNext
	}
	var target *lanPeer
	f.hub.mu.Lock()
	if _, joined := f.hub.peers[w.peer]; joined {
		for p := range f.hub.peers {
			if p.robot || p == w.peer {
				continue
			}
			if p.actorID == inviteeActor && visible(w.peer, p) {
				target = p
				break
			}
		}
	}
	f.hub.mu.Unlock()
	if target == nil {
		return realPartyPlan{}, transfer, false
	}
	raidChannel := false
	if client.gatewayRuntime != nil {
		_, raidChannel = client.raidEntrances[w.channelType]
	}
	standby := client.legionStandbyPartyScene(w)
	reject := func(reason string) dispatchAction {
		client.event(map[string]any{"kind": "town_real_party_rejected", "target_actor": inviteeActor, "error": reason, "attempt": "3/3",
			// 九条判据共用同一句 "ordinary public town required"，只看 reason 分不出
			// 是哪一条拦的（20261026 排查末世录待机区时踩过）：把输入一起落盘。
			"town": w.state.Position.Town, "area": w.state.Position.Area, "channel_type": w.channelType,
			"isolated": w.channelWorldIsolated, "raid_channel": raidChannel, "standby": standby, "invite_ack": answeringCMD10})
		if !answeringCMD10 {
			return dispatchHandled
		}
		// ACK10 error3 is the native generic refusal; body action0.
		if client.output.send(1, 10, []byte{0, 3, 0, 0}) != nil {
			return dispatchClose
		}
		return dispatchHandled
	}
	identity, ok := realPartySceneIdentity(w.peer)
	targetIdentity, targetOK := realPartySceneIdentity(target)
	if !ok || !targetOK || w.characters == nil || targetIdentity != w.characters.ChannelContext || w.activeDungeon != nil || w.selectingDungeon || (!standby && (w.channelWorldIsolated || raidChannel || w.specialTowns[w.state.Position.Town])) {
		return realPartyPlan{}, reject("ordinary public town required"), false
	}
	party := f.parties[w.peer]
	if party != nil && party.run != nil && party.run.active() {
		return realPartyPlan{}, reject("party has an active dungeon"), false
	}
	if member := f.membership[w.peer]; member != nil && member != party {
		return realPartyPlan{}, reject("inviter already belongs to another party"), false
	}
	if member := f.membership[target]; member != nil && member != party {
		return realPartyPlan{}, reject("target already in another party"), false
	}
	if party != nil && f.membership[target] == party {
		// An already joined member must not restart a completed connection
		// when its context menu is used repeatedly.
		if answeringCMD10 {
			if client.output.send(1, 10, []byte{1}) != nil {
				return realPartyPlan{}, dispatchClose, false
			}
		}
		client.event(map[string]any{"kind": "town_real_party_duplicate_invite", "target_actor": inviteeActor, "party_id": party.id, "attempt": "3/3"})
		return realPartyPlan{}, dispatchHandled, false
	}
	if party != nil && len(party.members) >= 4 {
		return realPartyPlan{}, reject("party full"), false
	}
	f.hub.mu.Lock()
	selfKey, selfIP := w.peer.udpKey, w.peer.advertiseIP
	selfReady := w.peer.nativeReady && w.peer.udpKey != 0
	targetKey, targetIP := target.udpKey, target.advertiseIP
	targetReady := target.nativeReady && target.udpKey != 0
	f.hub.mu.Unlock()
	if !selfReady {
		key, e := client.townRobotNativeKey()
		if e != nil {
			return realPartyPlan{}, reject(e.Error()), false
		}
		selfKey = key
		f.hub.mu.Lock()
		w.peer.udpKey, w.peer.nativeReady = key, true
		f.hub.mu.Unlock()
	}
	if !targetReady {
		return realPartyPlan{}, reject("peer native key unavailable"), false
	}
	return realPartyPlan{party: party, target: target, inviteeActor: inviteeActor, identity: identity, selfKey: selfKey, selfIP: selfIP, targetKey: targetKey, targetIP: targetIP, ackInvite: answeringCMD10, reject: reject}, dispatchHandled, true
}

// formRealPartyLocked carries the inviter's invitee into a town party:
// it builds or expands the transports, ACKs the CMD10, and publishes the
// roster to every member. The fleet lock must be held and client/w must be
// the inviter's own connection. It runs directly on the legacy flow and, on
// the confirm flow, inside the inviter's partyTasks so the popup accept never
// touches another connection's worldSession.
func (f *townPartyFleet) formRealPartyLocked(client *gameConnection, w *worldSession, plan realPartyPlan) dispatchAction {
	party, target := plan.party, plan.target
	identity, inviteeActor, reject := plan.identity, plan.inviteeActor, plan.reject
	selfKey, selfIP, targetKey, targetIP := plan.selfKey, plan.selfIP, plan.targetKey, plan.targetIP
	partyWasNew := party == nil
	if partyWasNew {
		id, e := f.nextPartyIDLocked()
		if e != nil {
			return reject(e.Error())
		}
		ownerTransport := &townRobotTransport{ownerActor: w.peer.actorID, ownerKey: selfKey, openRemote: true, advertiseIP: selfIP, send: client.output.send, event: client.event}
		memberEvent := func(v map[string]any) {
			v["member_actor"] = target.actorID
			client.event(v)
		}
		targetTransport := &townRobotTransport{ownerActor: target.actorID, ownerKey: targetKey, openRemote: true, advertiseIP: targetIP, send: target.send, event: memberEvent}
		if e := ownerTransport.add(target.actorID); e != nil {
			ownerTransport.close()
			targetTransport.close()
			return reject(e.Error())
		}
		if e := targetTransport.add(w.peer.actorID); e != nil {
			ownerTransport.close()
			targetTransport.close()
			return reject(e.Error())
		}
		party = &townParty{id: id, identity: identity, owner: w.peer, members: []*lanPeer{w.peer, target}, transports: map[*lanPeer]*townRobotTransport{w.peer: ownerTransport, target: targetTransport}}
	} else {
		// Expansion: every existing member's transport gains a socket for the
		// newcomer, and the newcomer's transport impersonates all of them.
		memberEvent := func(v map[string]any) {
			v["member_actor"] = target.actorID
			client.event(v)
		}
		newTransport := &townRobotTransport{ownerActor: target.actorID, ownerKey: targetKey, openRemote: true, advertiseIP: targetIP, send: target.send, event: memberEvent}
		added := []*townRobotTransport{}
		complete := true
		for _, m := range party.members {
			t := party.transports[m]
			if t == nil {
				continue
			}
			if e := t.add(target.actorID); e != nil {
				complete = false
				break
			}
			added = append(added, t)
		}
		if complete {
			for _, m := range party.members {
				if e := newTransport.add(m.actorID); e != nil {
					complete = false
					break
				}
			}
		}
		if !complete {
			newTransport.close()
			for _, t := range added {
				t.remove(target.actorID)
			}
			return reject("transport sockets unavailable")
		}
		party.transports[target] = newTransport
		party.members = append(party.members, target)
	}
	actors := party.actorList()
	if plan.ackInvite {
		if client.output.send(1, 10, []byte{1}) != nil {
			return f.inviteFailed(party, target, partyWasNew)
		}
	}
	if gone := w.takeOrdinarySoloPartyGone(); gone != nil {
		if client.output.send(0, 9, gone) != nil {
			return f.inviteFailed(party, target, partyWasNew)
		}
	}
	// N10 is a dismissal notification, not a prerequisite for joining.
	// Publish the roster without telling the newcomer it has been kicked.
	for _, m := range party.members {
		if e := sendRealPartyView(m, party, actors); e != nil {
			return f.inviteFailed(party, target, partyWasNew)
		}
	}
	f.parties[party.owner] = party
	f.membership[w.peer] = party
	f.membership[target] = party
	w.soloPartyReady = false // An ordinary town roster is not a dungeon bootstrap.
	client.event(map[string]any{"kind": "town_real_party_joined", "target_actor": inviteeActor, "party_id": party.id, "actors": actors, "attempt": "3/3"})
	return dispatchHandled
}

// partyInvitePopupTTL 是弹窗等待接受的上限：原生客户端除两个按钮外没有任何
// 「邀请过期」通知，超时后服务端只能自行丢弃这条 pending。
const partyInvitePopupTTL = 2 * time.Minute

// openPartyPopup 记下这条待确认邀请，并把 56B NOTI7 发给被邀请者：subcode0 且
// pending-vector 键为 0（正文 +36）时原生客户端才弹 widget-1105，而不是自动应答。
// 建队要等 CMD11 action10，所以这里只回 ACK10 成功（邀请者的原生邀请界面需要一个
// 结果），不建 transport、不发名册。
func (f *townPartyFleet) openPartyPopup(client *gameConnection, w *worldSession, plan realPartyPlan, request []byte) dispatchAction {
	notice, e := protocol.PartyInvitePopupNotice115(request, w.peer.actorID)
	if e != nil {
		client.event(map[string]any{"kind": "town_real_party_popup_notice_failed", "target_actor": plan.inviteeActor, "error": e.Error(), "attempt": "3/3"})
		return dispatchHandled
	}
	if plan.target.send == nil {
		return dispatchHandled
	}
	if e := plan.target.send(0, 7, notice); e != nil {
		return dispatchClose
	}
	if f.pending == nil {
		f.pending = map[uint16]*pendingPartyInvite{}
	}
	// map 键就是邀请者 actor：弹窗回包带的正是弹窗缓存里的邀请者编址。一个邀请者
	// 同时只挂一条待确认邀请，重复邀请会覆盖旧条目，而旧条目本来也不会有人应答。
	f.pending[w.peer.actorID] = &pendingPartyInvite{inviteeActor: plan.inviteeActor, createdAt: time.Now()}
	if client.output.send(1, 10, []byte{1}) != nil {
		delete(f.pending, w.peer.actorID)
		return dispatchClose
	}
	client.event(map[string]any{"kind": "town_real_party_popup_sent", "target_actor": plan.inviteeActor, "inviter_actor": w.peer.actorID, "attempt": "3/3"})
	return dispatchHandled
}

// dispatchPartyPopupResponse 消费被邀请者的 CMD11 [u16 actor, u8 action, u8 flag]。
// actor 是弹窗里的邀请者 actor（IDA sub_1469ACC30 用弹窗缓存的邀请者编址回包）：
// action10 = 接受按钮，action0 = 拒绝按钮。接受必须交给邀请者自己的连接协程
// （peer.partyTasks）：建队要读写邀请者的 worldSession，在被邀请者协程里碰它就是
// 数据竞争。拒绝与其它 action 没有任何可证的原生回执（取证文档 §5 缺口一），所以
// 只落事件、丢弃 pending，不猜测通知。超时不在这里判：dispatchRealParty 进任何
// 分支前都会 pruneLocked()，过期的 pending 早已被丢掉，这条回包于是原样让路。
func (f *townPartyFleet) dispatchPartyPopupResponse(client *gameConnection, w *worldSession, p []byte) dispatchAction {
	actor, action, flag, e := protocol.DecodePartyInviteResponse115(p)
	if e != nil {
		return dispatchHandled
	}
	pending := f.pending[actor]
	if pending == nil || pending.inviteeActor != w.peer.actorID {
		return dispatchNext
	}
	delete(f.pending, actor)
	switch action {
	case 10:
		f.hub.mu.Lock()
		var inviterPeer *lanPeer
		for q := range f.hub.peers {
			if !q.robot && q.actorID == actor {
				inviterPeer = q
				break
			}
		}
		f.hub.mu.Unlock()
		inviteeActor := w.peer.actorID
		if inviterPeer == nil || inviterPeer.partyTasks == nil {
			client.event(map[string]any{"kind": "town_real_party_popup_accept_dropped", "inviter_actor": actor, "reason": "inviter peer unavailable", "attempt": "3/3"})
			return dispatchHandled
		}
		select {
		case inviterPeer.partyTasks <- func(target *gameConnection) { f.completeRealPartyInvite(target, actor, inviteeActor) }:
			client.event(map[string]any{"kind": "town_real_party_popup_accepted", "inviter_actor": actor, "responder_actor": inviteeActor, "attempt": "3/3"})
		default:
			client.event(map[string]any{"kind": "town_real_party_popup_accept_dropped", "inviter_actor": actor, "reason": "inviter task queue full", "attempt": "3/3"})
		}
	case 0:
		client.event(map[string]any{"kind": "town_real_party_popup_declined", "inviter_actor": actor, "flag": flag, "attempt": "3/3"})
	default:
		client.event(map[string]any{"kind": "town_real_party_popup_response", "inviter_actor": actor, "action": action, "flag": flag, "attempt": "3/3"})
	}
	return dispatchHandled
}

// completeRealPartyInvite 在邀请者自身的连接协程上执行弹窗接受后的建队：先按
// 邀请者当前的会话状态重放一遍建队判据（弹窗窗口里可能已换城、进本、被别的队
// 占掉），通过才真正建队。此时不再对早就 ACK 成功的 CMD10 补任何帧，所以
// answeringCMD10 传 false。
func (f *townPartyFleet) completeRealPartyInvite(client *gameConnection, inviterActor, inviteeActor uint16) {
	if client == nil || !client.bootstrapped || client.worldState == nil || client.selectedCharacterID == 0 {
		return
	}
	w := client.worldState
	if w.peer == nil || w.peer.actorID != inviterActor || w.role.ID != client.selectedCharacterID {
		return
	}
	f.mu.Lock()
	defer f.mu.Unlock()
	f.pruneLocked()
	plan, _, planned := f.planRealPartyInvite(client, w, inviteeActor, false)
	if !planned {
		return
	}
	if action := f.formRealPartyLocked(client, w, plan); action != dispatchHandled {
		// 任务上下文里没有 dispatch 返回值可用；发送失败会由本连接下一次写帧自行收敛。
		client.event(map[string]any{"kind": "town_real_party_popup_form_failed", "inviter_actor": inviterActor, "target_actor": inviteeActor, "action": int(action), "attempt": "3/3"})
	}
}

// inviteFailed unwinds a half-announced invitation: a new party dissolves
// silently, an expansion only drops the newcomer again. The failing caller's
// connection closes either way.
func (f *townPartyFleet) inviteFailed(party *townParty, target *lanPeer, partyWasNew bool) dispatchAction {
	if partyWasNew {
		f.dissolveLocked(party, false)
	} else {
		f.removeMemberLocked(party, target)
	}
	return dispatchClose
}

func (party *townParty) actorList() []uint16 {
	actors := make([]uint16, 0, len(party.members))
	for _, m := range party.members {
		actors = append(actors, m.actorID)
	}
	return actors
}

// sendRealPartyView announces one member's own endpoints (NOTI11) before the
// shared roster (NOTI9), the same order the robot flow publishes them.
func sendRealPartyView(member *lanPeer, party *townParty, actors []uint16) error {
	t := party.transports[member]
	if t == nil || member.send == nil {
		return fmt.Errorf("real party transport missing")
	}
	if err := t.setPartyRoster(actors); err != nil {
		return err
	}
	roster, e := protocol.OrdinaryPartyRoster115(party.id, party.identity, actors)
	if e != nil {
		return e
	}
	endpoints, e := t.endpoints()
	if e != nil {
		return e
	}
	if e := member.send(0, 11, endpoints); e != nil {
		return e
	}
	if e := member.send(0, 9, roster); e != nil {
		return e
	}
	// N153 drives the town party-frame bars for the other members (native
	// reader info+534). The robot fleet has always sent it; the real-player
	// roster stayed blank in town until 2026-10-26 because this step was
	// missing. In-dungeon HP/MP still rides the UDP combat state.
	var others []uint16
	for _, actor := range actors {
		if actor != member.actorID {
			others = append(others, actor)
		}
	}
	if len(others) == 0 {
		return nil
	}
	vitals, e := protocol.PartyTownVitals115(others)
	if e != nil {
		return e
	}
	return member.send(0, 153, vitals)
}

func (f *townPartyFleet) nextPartyIDLocked() (uint16, error) {
	for i := 0; i < 65534; i++ {
		f.nextPartyID++
		if f.nextPartyID == 0 || f.nextPartyID == 65535 {
			f.nextPartyID = 1
		}
		used := false
		for _, p := range f.parties {
			if p.id == f.nextPartyID {
				used = true
				break
			}
		}
		if !used {
			return f.nextPartyID, nil
		}
	}
	return 0, fmt.Errorf("no session party identity available")
}

// memberLeaves runs on the leaver's own connection, so its worldSession is
// safe to touch. The leaver is dismissed directly; every other member is
// refreshed through its own send closure.
func (f *townPartyFleet) memberLeaves(client *gameConnection, w *worldSession, party *townParty) dispatchAction {
	leaver := w.peer
	if client.output.send(1, 13, []byte{1}) != nil {
		return dispatchClose
	}
	f.removeMemberLocked(party, leaver)
	gone, _ := protocol.OrdinaryPartyGone115(party.id, party.identity)
	if client.output.send(0, 10, []byte{0, 0}) != nil || client.output.send(0, 9, gone) != nil {
		return dispatchClose
	}
	w.soloPartyReady = false
	if e := f.publishRemainingLocked(party); e != nil {
		return dispatchClose
	}
	client.event(map[string]any{"kind": "town_real_party_left", "party_id": party.id, "actors": party.actorList(), "attempt": "3/3"})
	return dispatchHandled
}

// ownerKicks runs on the owner's connection. The kicked member runs another
// connection: it is notified through its own send closure and its
// worldSession fields stay untouched (cross-goroutine).
func (f *townPartyFleet) ownerKicks(client *gameConnection, w *worldSession, party *townParty, slot byte) dispatchAction {
	target := party.members[slot]
	if client.output.send(1, 14, []byte{1}) != nil {
		return dispatchClose
	}
	f.removeMemberLocked(party, target)
	f.dismissLocked(party, target)
	if e := f.publishRemainingLocked(party); e != nil {
		return dispatchClose
	}
	w.soloPartyReady = false
	client.event(map[string]any{"kind": "town_real_party_kicked", "party_id": party.id, "actor": target.actorID, "slot": slot, "remaining": len(party.members), "attempt": "3/3"})
	return dispatchHandled
}

// removeMemberLocked drops one member from the party: closes its transport,
// removes its socket from every other member's transport and updates both
// indexes. An owner that leaves hands the party to the first survivor.
// Caller holds fleet.mu.
func (f *townPartyFleet) removeMemberLocked(party *townParty, member *lanPeer) {
	if party.run != nil {
		party.run.memberLeft(member)
	}
	if t := party.transports[member]; t != nil {
		t.close()
	}
	delete(party.transports, member)
	for i, m := range party.members {
		if m == member {
			party.members = append(party.members[:i], party.members[i+1:]...)
			break
		}
	}
	delete(f.membership, member)
	for _, m := range party.members {
		if t := party.transports[m]; t != nil {
			t.remove(member.actorID)
		}
	}
	if party.owner == member && len(party.members) > 0 {
		party.owner = party.members[0]
		delete(f.parties, member)
		f.parties[party.owner] = party
	}
}

// publishRemainingLocked refreshes every survivor after a roster change. A
// single survivor is dismissed once its active dungeon has ended.
func (f *townPartyFleet) publishRemainingLocked(party *townParty) error {
	if len(party.members) == 0 {
		delete(f.parties, party.owner)
		return nil
	}
	if len(party.members) == 1 {
		// A survivor still in the dungeon keeps its transport until return.
		if party.run != nil && party.run.active() {
			return nil
		}
		last := party.members[0]
		f.dismissLocked(party, last)
		f.dissolveLocked(party, false)
		return nil
	}
	actors := party.actorList()
	for _, m := range party.members {
		if e := sendRealPartyView(m, party, actors); e != nil {
			return e
		}
	}
	return nil
}

// dismissLocked tells one member its party is gone (N10 reset + N9 gone).
func (f *townPartyFleet) dismissLocked(party *townParty, member *lanPeer) {
	if member.send == nil {
		return
	}
	member.send(0, 10, []byte{0, 0})
	if gone, e := protocol.OrdinaryPartyGone115(party.id, party.identity); e == nil {
		member.send(0, 9, gone)
	}
}

// dissolveLocked releases the whole party. Survivors are only notified when
// notify is set and still registered in the hub; a departing member that no
// longer has a connection is skipped. Caller holds fleet.mu.
func (f *townPartyFleet) dissolveLocked(party *townParty, notify bool) {
	if party.run != nil {
		party.run.cancel()
	}
	for _, m := range party.members {
		if t := party.transports[m]; t != nil {
			t.close()
		}
		delete(f.membership, m)
		if notify {
			f.hub.mu.Lock()
			_, alive := f.hub.peers[m]
			f.hub.mu.Unlock()
			if alive {
				f.dismissLocked(party, m)
			}
		}
	}
	delete(f.parties, party.owner)
}

// pruneLocked releases every party that still lists a departed peer, notifying
// the survivors so their UI does not keep a ghost roster. Callers hold
// fleet.mu; the hub lock is taken inside, never the reverse.
func (f *townPartyFleet) pruneLocked() {
	f.prunePendingLocked()
	for _, party := range f.parties {
		var stale []*lanPeer
		f.hub.mu.Lock()
		for _, m := range party.members {
			if _, ok := f.hub.peers[m]; !ok {
				stale = append(stale, m)
			}
		}
		f.hub.mu.Unlock()
		if len(stale) > 0 {
			for _, member := range stale {
				f.removeMemberLocked(party, member)
			}
			f.publishRemainingLocked(party)
		}
	}
}

// prunePendingLocked 丢掉不会再有人应答的待确认邀请：双方任一方已离开 hub，
// 或已超过弹窗等待上限。调用者持有 f.mu。
func (f *townPartyFleet) prunePendingLocked() {
	if len(f.pending) == 0 {
		return
	}
	live := make(map[uint16]bool, len(f.pending)*2)
	f.hub.mu.Lock()
	for p := range f.hub.peers {
		if !p.robot {
			live[p.actorID] = true
		}
	}
	f.hub.mu.Unlock()
	for actor, pending := range f.pending {
		if !live[actor] || !live[pending.inviteeActor] || time.Since(pending.createdAt) > partyInvitePopupTTL {
			delete(f.pending, actor)
		}
	}
}

// Called after the hub released its lock. Removing one peer must not silently
// dissolve a healthy three/four-player party or leave pending entry work alive.
func (f *townPartyFleet) depart(member *lanPeer) {
	f.mu.Lock()
	defer f.mu.Unlock()
	if party := f.membership[member]; party != nil {
		f.removeMemberLocked(party, member)
		f.publishRemainingLocked(party)
	}
	f.prunePendingLocked()
}
