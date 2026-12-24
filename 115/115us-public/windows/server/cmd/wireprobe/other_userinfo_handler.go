// [115US-NEW:multi-account] 二开新增（上游基线无此文件）
package main

import (
	"context"
	"time"

	"dfolan/internal/game/protocol"
)

// dispatchOtherUserInfo 统一处理「查看其他玩家详细信息」请求。
//
// 已验证的 C2S 入口：
//   - CMD 8 mode 3 (USERINFO_REQUEST, mode=3 表示查看他人)
//     dispatchTownRobotInspect 只处理机器人目标，真人目标 return dispatchNext
//     后由本 handler 接管。
//
// Reply: NOTI 2 mode 3，用 protocol.OtherUserInfoReply115 序列化。
// CMD116/NOTI501 是另一条协议，未验证布局前不能套用本正文。
// 真人角色数据从数据库 Store.AdminCharacter 加载；城镇机器人由
// dispatchTownRobotInspect 处理（本 handler 不接手）。
//
// 锁顺序：先 hub.mu 查 peer → 解锁 → 查数据库（不嵌套 fleet lock）。
func (client *gameConnection) dispatchOtherUserInfo(q *clientRequest) dispatchAction {
	// Only the native CMD8 mode-3 reader is covered by this projection.
	var actor uint16
	switch q.frame.ID {
	case 8:
		a, mode, err := protocol.DecodeUserInfoRequest(q.plaintext)
		if err != nil || mode != 3 {
			return dispatchNext
		}
		actor = a
	default:
		return dispatchNext
	}
	if actor == 0 || actor == 65535 {
		return dispatchHandled
	}

	w := client.worldState
	if !q.verified || !client.bootstrapped || client.hub == nil || client.characters == nil || w == nil || w.peer == nil || client.selectedCharacterID == 0 || w.role.ID != client.selectedCharacterID || w.role.AccountID != w.account || w.peer.roleID != w.role.ID {
		return dispatchHandled
	}

	// Step 1: hub.mu 下查可见 peer（只查 peer，不碰 fleet）
	target, ok := w.visiblePlayerIdentity(actor)
	if !ok {
		client.event(map[string]any{"kind": "other_userinfo_target_not_found", "actor": actor})
		return dispatchHandled
	}

	// Step 2: 真人 —— 从数据库加载完整角色数据
	if w.store == nil {
		client.event(map[string]any{"kind": "other_userinfo_no_store", "actor": actor})
		return dispatchHandled
	}
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	role, err := w.store.AdminCharacter(ctx, target.roleID)
	if err != nil {
		client.event(map[string]any{"kind": "other_userinfo_load_failed", "actor": actor, "role_id": target.roleID, "error": err.Error()})
		return dispatchHandled
	}
	if role.ID != target.roleID || role.AccountID <= 0 || !w.sameVisiblePlayer(actor, target) {
		return dispatchHandled
	}
	// Step 3: 投影为 mode-3 OtherUserInfo（不带账号/公会/社交元数据）
	role.WireID = actor
	body, err := client.characters.PlayerInfo115(role, target.context)
	if err != nil {
		client.event(map[string]any{"kind": "other_userinfo_projection_failed", "actor": actor, "error": err.Error()})
		return dispatchHandled
	}
	if err = client.output.send(0, 2, body); err != nil {
		return dispatchClose
	}
	client.event(map[string]any{"kind": "other_userinfo_sent", "actor": actor, "role_id": target.roleID})
	return dispatchHandled
}
