// [115US-NEW:social-friend] 二开新增（上游基线无此文件）
package main

// 好友链路 c2s 分发：CMD1431（加好友）/1432（接受）/1433（删除）/1434（拒绝或取消）
// /1435（好友备注与分组）/1677（客户端好友面板打开时的申请列表刷新）。
// 处理体逐段对照官服 wireprobe 参考实现的 dispatchSocial 对应分支（含回包时序与日志事件）。
// 接入点在 dispatchAccountQueries：dispatchSocialProfile 之后、dispatchSocialPreflight 之前 ——
// 新站先接管「目标真实存在」的请求；preflight 只剩自加（217）与目标不存在（21）的兜底。

import (
	"context"
	"dfolan/internal/database"
	"dfolan/internal/game/protocol"
	"errors"
	"time"
)

func (client *gameConnection) dispatchSocialFriends(requestData *clientRequest) dispatchAction {
	if !client.bootstrapped || requestData.frame.Type != 1 || !requestData.verified {
		return dispatchNext
	}
	w := client.worldState
	switch requestData.frame.ID {
	case 1431, 1432, 1433, 1434, 1435:
		// 官服 1431-1435 前置：会话、对端与持久化存储齐备，且帧属于当前登录账号。
		if w == nil || w.peer == nil || w.store == nil || w.account != client.developmentAccount || w.role.Name == "" {
			return dispatchNext
		}
	case 1677:
		if w == nil || w.peer == nil {
			return dispatchNext
		}
	default:
		return dispatchNext
	}
	switch requestData.frame.ID {
	case 1431:
		return client.dispatchFriendAdd(requestData, w)
	case 1432:
		return client.dispatchFriendAccept(requestData, w)
	case 1433:
		return client.dispatchFriendDelete(requestData, w)
	case 1434:
		return client.dispatchFriendRefuse(requestData, w)
	case 1435:
		return client.dispatchFriendInfo(requestData, w)
	case 1677:
		return client.dispatchFriendRequestRefresh(requestData, w)
	}
	return dispatchNext
}

// dispatchFriendAdd 处理 CMD1431。官服时序（双机抓包）：发起者本机回执（s2c 1431 ACK）
// 之后，双方各自收到 1365 申请列表。
func (client *gameConnection) dispatchFriendAdd(requestData *clientRequest, w *worldSession) dispatchAction {
	req, err := protocol.DecodeFriendAddRequest(requestData.plaintext)
	if err != nil {
		client.event(map[string]any{"kind": "friend_add_decode_rejected", "reason": err.Error(), "bytes": len(requestData.plaintext)})
		// 解析失败落回 preflight（用旧解码器再校验一次，必要时给 21 拒绝）。
		return dispatchNext
	}
	res, err := w.relayFriendAddTarget(req.Names)
	if err != nil {
		client.event(map[string]any{"kind": "friend_relay_failed", "reason": err.Error(), "token": res.token})
		return dispatchClose
	}
	if res.delivered > 0 {
		if body, err := w.friendRequestList(); err == nil {
			if err = client.output.send(0, 1365, body); err != nil {
				return dispatchClose
			}
		}
		if err := client.output.send(1, 1431, protocol.AccountFriendAddReply(req.Names[0])); err != nil {
			return dispatchClose
		}
		client.event(map[string]any{
			"kind": "friend_add_relayed", "matched_by": res.matchedBy, "scope": res.scope,
			"name": res.name, "block_index": res.blockIndex, "token": res.token,
			"target_char": res.targetChar, "target_account": res.targetAccount, "delivered": res.delivered,
		})
		return dispatchHandled
	}
	// 对端不在线：目标在库里真实存在时把申请持久化，对端上线时经登录帧可见。
	if res.candidate {
		if client.dispatchFriendAddOffline(w, req, res) {
			return dispatchHandled
		}
		// 目标不存在：落回 preflight 的 21 拒绝（保持既有行为）。
		return dispatchNext
	}
	// 无候选（自加或空名）：落回 preflight 的 217 拒绝（保持既有行为）。
	return dispatchNext
}

// dispatchFriendAddOffline 把「目标不在线但真实存在」的加好友申请写库。返回 false 表示
// 目标无法唯一确定（不存在或一个账号多角色时无法选定目标角色），调用方落回 preflight。
func (client *gameConnection) dispatchFriendAddOffline(w *worldSession, req protocol.FriendAddRequest, res handoffResult) bool {
	name := res.name
	if name == "" {
		return false
	}
	ctx, cancel := context.WithTimeout(context.Background(), friendWriteTimeout)
	defer cancel()
	var (
		targetChar    string
		targetAccount string
		targetID      int64
	)
	if aid, err := client.gameStore.CharacterOwnerByName(ctx, name); err == nil {
		targetID = aid
		targetChar = name
	} else if !errors.Is(err, database.ErrNotFound) {
		client.event(map[string]any{"kind": "friend_add_offline_lookup_failed", "name": name, "reason": err.Error()})
		return false
	}
	if targetID == 0 {
		if aid, err := client.gameStore.AccountIDByAdventureName(ctx, name); err == nil {
			targetID = aid
		} else if !errors.Is(err, database.ErrNotFound) {
			client.event(map[string]any{"kind": "friend_add_offline_lookup_failed", "name": name, "reason": err.Error()})
			return false
		}
	}
	if targetID == 0 {
		if aid, err := client.gameStore.DevelopmentAccount(ctx, name); err == nil {
			targetID = aid
		} else if !errors.Is(err, database.ErrNotFound) {
			client.event(map[string]any{"kind": "friend_add_offline_lookup_failed", "name": name, "reason": err.Error()})
			return false
		}
	}
	if targetID <= 0 {
		return false
	}
	username, err := client.gameStore.AccountUsernameByID(ctx, targetID)
	if err != nil {
		client.event(map[string]any{"kind": "friend_add_offline_lookup_failed", "name": name, "reason": err.Error()})
		return false
	}
	targetAccount = username
	if targetChar == "" {
		// 按冒险团名/账号名命中的目标：申请最终以 (目标角色, 发起者) 为键装载，必须有
		// 确定的目标角色。账号只有一个在用角色时取之；多角色无法唯一确定 → 不持久化，
		// 落回 preflight（宁可拒绝也不把申请记到错误角色名下）。
		roles, err := client.gameStore.Characters(ctx, targetID)
		if err != nil || len(roles) != 1 {
			client.event(map[string]any{"kind": "friend_add_offline_ambiguous", "name": name, "account": targetAccount, "roles": len(roles), "reason": err})
			return false
		}
		targetChar = roles[0].Name
	}
	pend := pendingFriendRequest{
		requestedName:      name,
		message:            req.Names[1],
		token:              res.token,
		requesterChar:      w.role.Name,
		requesterAccount:   w.peer.accountName,
		requesterAccountID: client.developmentAccount,
		targetChar:         targetChar,
		targetAccount:      targetAccount,
	}
	if err := client.gameStore.RecordFriendRequest(ctx, database.FriendRequestRow{
		RequesterAccountID: pend.requesterAccountID,
		RequesterChar:      pend.requesterChar,
		RequesterAccount:   pend.requesterAccount,
		TargetChar:         pend.targetChar,
		TargetAccount:      pend.targetAccount,
		RequestedName:      pend.requestedName,
		Message:            pend.message,
		Token:              pend.token[:],
	}); err != nil {
		client.event(map[string]any{"kind": "friend_add_offline_persist_failed", "name": name, "reason": err.Error()})
		return false
	}
	onlineFriendRequests.record(targetChar, pend)
	// 持久化成功后给发起者本机回执（s2c 1431 ACK，官服同款 32 字节）。
	if err := client.output.send(1, 1431, protocol.AccountFriendAddReply(req.Names[0])); err != nil {
		return true
	}
	client.event(map[string]any{
		"kind": "friend_add_persisted", "name": name, "token": res.token,
		"target_char": targetChar, "target_account": targetAccount,
	})
	return true
}

// dispatchFriendAccept 处理 CMD1432。官服时序：s2c 1432 ACK → s2c 1365 空态 → s2c 1364
// 好友列表；ACK 在 committed 回调里发（申请消费成功之后、通知下发之前）。
func (client *gameConnection) dispatchFriendAccept(requestData *clientRequest, w *worldSession) dispatchAction {
	req, err := protocol.DecodeFriendAccept(requestData.plaintext)
	if err != nil {
		client.event(map[string]any{"kind": "friend_accept_decode_rejected", "reason": err.Error()})
		return dispatchNext
	}
	committed := func() error {
		if err := client.output.send(1, 1432, protocol.AccountFriendAcceptReplyWithSeparator(req.Names, req.Separator)); err != nil {
			return err
		}
		client.event(map[string]any{"kind": "friend_accept_ack", "names": req.Names[:]})
		return nil
	}
	res, err := w.acceptFriendCommitted(req.Names, committed)
	if err != nil {
		client.event(map[string]any{"kind": "friend_accept_failed", "reason": err.Error(), "names": req.Names[:]})
		return dispatchClose
	}
	if res.delivered == 0 {
		client.event(map[string]any{"kind": "friend_accept_unmatched", "names": req.Names[:]})
		return dispatchHandled
	}
	client.event(map[string]any{
		"kind": "friend_accept_committed", "matched_by": res.matchedBy, "name": res.name,
		"token": res.token, "delivered": res.delivered, "online_skipped": res.onlineSkipped,
	})
	return dispatchHandled
}

// dispatchFriendDelete 处理 CMD1433。官服时序：NOTI1366 删除通知 → s2c 1433 同号应答 →
// NOTI1364 刷新列表。
func (client *gameConnection) dispatchFriendDelete(requestData *clientRequest, w *worldSession) dispatchAction {
	name, err := protocol.DecodeFriendDelete(requestData.plaintext)
	if err != nil {
		client.event(map[string]any{"kind": "friend_delete_decode_rejected", "reason": err.Error()})
		return dispatchNext
	}
	display, removed := w.removeFriend(name)
	if !removed {
		client.event(map[string]any{"kind": "friend_delete_missing", "name": name})
		return dispatchHandled
	}
	stamp := protocol.FriendStampFor(name)
	if err := client.output.send(0, 1366, protocol.AccountFriendDeleteNotice(display, stamp)); err != nil {
		return dispatchClose
	}
	if err := client.output.send(1, 1433, protocol.AccountFriendDeleteReply(name, stamp)); err != nil {
		return dispatchClose
	}
	// 删除后下发刷新后的 1364 好友列表（官方在删除应答后紧邻一条 1364）。
	if body := w.friendList(); len(body) > 0 {
		if err := client.output.send(0, 1364, body); err != nil {
			return dispatchClose
		}
	}
	client.event(map[string]any{"kind": "friend_delete_committed", "name": name, "display": display})
	return dispatchHandled
}

// dispatchFriendRefuse 处理 CMD1434（拒绝入站申请 / 取消本机出站申请）。官服应答回显
// 上行首字节 flag 与名字块。
func (client *gameConnection) dispatchFriendRefuse(requestData *clientRequest, w *worldSession) dispatchAction {
	req, err := protocol.DecodeFriendRefuseCancel(requestData.plaintext)
	if err != nil {
		client.event(map[string]any{"kind": "friend_refuse_decode_rejected", "reason": err.Error()})
		return dispatchNext
	}
	found, err := w.refuseFriendRequest(req.Name)
	if err != nil {
		client.event(map[string]any{"kind": "friend_refuse_failed", "name": req.Name, "reason": err.Error()})
		return dispatchHandled
	}
	if err := client.output.send(1, 1434, protocol.AccountFriendRefuseReply(req.Flag, req.Name)); err != nil {
		return dispatchClose
	}
	client.event(map[string]any{"kind": "friend_refuse_committed", "name": req.Name, "found": found, "flag": req.Flag})
	return dispatchHandled
}

// dispatchFriendInfo 处理 CMD1435（好友备注 + 分组）。官服时序：s2c 1435 同号应答 →
// NOTI1364 刷新列表。
func (client *gameConnection) dispatchFriendInfo(requestData *clientRequest, w *worldSession) dispatchAction {
	req, err := protocol.DecodeFriendInfoUpdate(requestData.plaintext)
	if err != nil {
		client.event(map[string]any{"kind": "friend_info_decode_rejected", "reason": err.Error()})
		return dispatchNext
	}
	ctx, cancel := context.WithTimeout(context.Background(), friendWriteTimeout)
	defer cancel()
	if err := w.setFriendInfo(ctx, req.Name, req.Memo, int64(req.Group)); err != nil {
		client.event(map[string]any{"kind": "friend_info_update_failed", "name": req.Name, "reason": err.Error()})
		return dispatchHandled
	}
	if err := client.output.send(1, 1435, protocol.FriendInfoUpdateReply(req.Name, req.Memo, req.Group, protocol.FriendStampFor(req.Name))); err != nil {
		return dispatchClose
	}
	// 备注改完立刻刷新 1364，让本机好友列表显示新备注。
	if body := w.friendList(); len(body) > 0 {
		if err := client.output.send(0, 1364, body); err != nil {
			return dispatchClose
		}
	}
	client.event(map[string]any{"kind": "friend_info_committed", "name": req.Name, "group": req.Group, "memo_bytes": len(req.Memo)})
	return dispatchHandled
}

// dispatchFriendRequestRefresh 处理 CMD1677（客户端打开好友申请面板时刷新）。
// 官服时序：s2c 1365 申请列表（两个方向全量）→ s2c 1364 好友列表 → 逐个在线好友一条
// 「在线形态」1364。
func (client *gameConnection) dispatchFriendRequestRefresh(requestData *clientRequest, w *worldSession) dispatchAction {
	if len(requestData.plaintext) != 0 {
		client.event(map[string]any{"kind": "friend_request_refresh_rejected", "reason": "非空请求体", "bytes": len(requestData.plaintext)})
		return dispatchHandled
	}
	body, err := w.friendRequestList()
	if err != nil {
		// 列表构造失败时回空态，保证客户端仍能清掉本地申请列表。
		body = protocol.AccountFriendRequestEmpty()
	}
	if err := client.output.send(0, 1365, body); err != nil {
		return dispatchClose
	}
	if list := w.friendList(); len(list) > 0 {
		if err := client.output.send(0, 1364, list); err != nil {
			return dispatchClose
		}
	}
	if friendOnlineFormEnabled {
		for _, online := range w.friendOnlineLists() {
			if err := client.output.send(0, 1364, online); err != nil {
				return dispatchClose
			}
		}
	}
	client.event(map[string]any{"kind": "friend_request_refresh", "bytes": len(body), "at": time.Now().Unix()})
	return dispatchHandled
}
