// [115US-NEW:multi-account] 二开新增（上游基线无此文件）
package main

import (
	"dfolan/internal/game/protocol"
	"encoding/hex"
)

// dispatchPlayerContext 处理 REQUEST_PEER action 15：玩家在城镇里点击另一个
// 角色弹出的上下文菜单请求。真人玩家和城镇机器人都走同一条链；目标查
// 不到时原样放行给后续 handler（可能是已经离开、不在可见范围、或目标属
// 于尚未引入的场景）。
//
// 锁顺序严格遵循：hub.mu（仅查 peers）→ 解锁 → townParties.mu / townRobots.mu
// （分别查各自的 membership）。绝不嵌套 fleet lock 在 hub.mu 内，避免与
// dispatchTownRobotParty / dispatchRealParty 的 fleet→hub 顺序死锁。
func (client *gameConnection) dispatchPlayerContext(q *clientRequest) dispatchAction {
	if q.frame.ID != 10 || len(q.plaintext) < 3 || q.plaintext[2] != 15 {
		return dispatchNext
	}
	// Evidence only: retain the existing dispatch and reply behavior. A sent
	// reply does not prove that the client's popup resolver displayed a menu.
	evidence := map[string]any{
		"kind": "player_context_request", "diagnostic": "context-20261022",
		"verified": q.verified, "bootstrapped": client.bootstrapped,
		"request_bytes": len(q.plaintext),
	}
	note := func(reason string) {
		evidence["reason"] = reason
		if client.event != nil {
			client.event(evidence)
		}
	}
	if client.hub == nil {
		note("hub_missing")
		return dispatchNext
	}
	w := client.worldState
	if !q.verified || !client.bootstrapped || w == nil || w.peer == nil || client.selectedCharacterID == 0 || w.role.ID != client.selectedCharacterID || w.role.AccountID != w.account || w.peer.roleID != w.role.ID {
		evidence["world_present"] = w != nil
		if w != nil {
			evidence["peer_present"] = w.peer != nil
			evidence["selected_role_matches"] = client.selectedCharacterID != 0 && w.role.ID == client.selectedCharacterID
			evidence["account_matches"] = w.role.AccountID == w.account
			if w.peer != nil {
				evidence["peer_role_matches"] = w.peer.roleID == w.role.ID
			}
		}
		note("identity_not_ready")
		return dispatchHandled
	}
	actor, err := protocol.DecodePlayerContext115(q.plaintext)
	if err != nil {
		evidence["error"] = err.Error()
		note("invalid_request")
		return dispatchHandled
	}
	evidence["target_actor"] = actor
	evidence["requester_actor"] = w.peer.actorID
	// Step 1: hub.mu 下只查可见 peer（不碰任何 fleet 数据结构）
	client.hub.mu.Lock()
	evidence["requester_scene"] = playerContextSceneEvidence(w.peer)
	var target *lanPeer
	for p := range client.hub.peers {
		if p.actorID != actor {
			continue
		}
		evidence["target_scene"] = playerContextSceneEvidence(p)
		if visible(w.peer, p) {
			target = p
			break
		}
	}
	client.hub.mu.Unlock()
	if target == nil {
		if _, found := evidence["target_scene"]; found {
			note("target_not_visible")
		} else {
			note("target_not_registered")
		}
		return dispatchNext
	}
	// Step 2: 在各自 fleet lock 下独立查 party，绝不加嵌套锁
	partyID := uint16(65535)
	if client.hub.townParties != nil {
		client.hub.townParties.mu.Lock()
		if party := client.hub.townParties.membership[target]; party != nil {
			partyID = party.id
		}
		client.hub.townParties.mu.Unlock()
	}
	if partyID == 65535 && client.hub.townRobots != nil {
		client.hub.townRobots.mu.Lock()
		for _, party := range client.hub.townRobots.parties {
			for _, bot := range party.bots {
				if bot.peer.actorID == actor {
					partyID = party.id
					break
				}
			}
			if partyID != 65535 {
				break
			}
		}
		client.hub.townRobots.mu.Unlock()
	}
	body, err := protocol.PlayerContextReply115(actor, w.peer.actorID, partyID)
	if err != nil {
		evidence["error"] = err.Error()
		evidence["target_party"] = partyID
		note("invalid_reply_identity")
		return dispatchHandled
	}
	if err = client.output.send(0, 7, body); err != nil {
		evidence["error"] = err.Error()
		note("send_failed")
		return dispatchClose
	}
	evidence["kind"] = "player_context_sent"
	evidence["target_party"] = partyID
	evidence["reply_hex"] = hex.EncodeToString(body)
	note("reply_written")
	return dispatchHandled
}

// Caller holds hub.mu; return values, never a pointer to mutable peer state.
func playerContextSceneEvidence(p *lanPeer) map[string]any {
	return map[string]any{
		"channel": p.channel, "town": p.town, "area": p.area,
		"placed": p.placed, "private": p.private, "info_present": p.info != nil,
	}
}
