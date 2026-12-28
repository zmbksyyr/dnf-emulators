// [115US-NEW:social-friend] 二开新增（上游基线无此文件）
package main

import (
	"context"
	"dfolan/internal/character"
	"dfolan/internal/database"
	"dfolan/internal/game/protocol"
	"encoding/binary"
	"encoding/json"
	"errors"
	"fmt"
	"sort"
)

var errFriendRequestCounterpartMissing = errors.New("申请对方账号或活动角色不存在")

func (w *worldSession) validateSocialOwner() error {
	if w == nil || w.peer == nil || w.role.Name == "" || w.role.Name != w.peer.name || w.role.ID != w.peer.roleID {
		return fmt.Errorf("社交列表身份不属于当前连接")
	}
	if w.role.AccountID > 0 && w.account != w.role.AccountID {
		return fmt.Errorf("社交列表账号不属于当前会话")
	}
	return nil
}

// 持久申请的内部投递只认角色和登录账号，不参与用户输入的别名搜索。
func (w *worldSession) resolveFriendIdentity(char, account string, accountID int64) (*lanPeer, error) {
	if w == nil || char == "" || (w.store != nil && account == "") {
		return nil, nil
	}
	var candidates []*lanPeer
	if w.hub != nil {
		w.hub.mu.Lock()
		for p := range w.hub.peers {
			// 目标 lanPeer 没有 closing 标记：离线连接由 lanHub.depart 从 hub.peers
			// 移除（并同步注销在线目录），这里只需过滤不可发送的连接。
			if p.name == char && p.accountName == account && p.send != nil {
				candidates = append(candidates, p)
			}
		}
		w.hub.mu.Unlock()
	}
	for _, e := range onlinePeers.lookupByName(char, nil) {
		if e.accountName == account {
			candidates = append(candidates, e.peer)
		}
	}
	for _, p := range candidates {
		if p.name != char || p.accountName != account {
			continue
		}
		if w.store != nil && accountID > 0 {
			ctx, cancel := context.WithTimeout(context.Background(), friendWriteTimeout)
			owner, err := w.store.DevelopmentCharacterAccount(ctx, p.roleID)
			cancel()
			if errors.Is(err, database.ErrNotFound) {
				continue
			}
			if err != nil {
				return nil, err
			}
			if owner != accountID {
				continue
			}
		}
		return p, nil
	}
	return nil, nil
}

func (w *worldSession) socialPeerSession(to *lanPeer, owner string, role int64) (*worldSession, error) {
	session := &worldSession{peer: to, role: database.Character{ID: role, Name: owner}, store: w.store, hub: w.hub, characters: w.characters}
	if err := session.validateSocialOwner(); err != nil {
		return nil, err
	}
	if to.send == nil {
		return nil, fmt.Errorf("社交通知连接不可发送")
	}
	if w.store != nil {
		ctx, cancel := context.WithTimeout(context.Background(), friendWriteTimeout)
		defer cancel()
		a, err := w.store.DevelopmentAccount(ctx, to.accountName)
		if err != nil {
			return nil, err
		}
		account, err := w.store.DevelopmentCharacterAccount(ctx, role)
		if err != nil {
			return nil, err
		}
		if account != a || (to == w.peer && w.account > 0 && account != w.account) {
			return nil, fmt.Errorf("社交通知角色与连接账号不一致")
		}
		session.account, session.role.AccountID = account, account
	}
	return session, nil
}

func pendingFromStorage(r database.FriendRequestRow) pendingFriendRequest {
	var token [4]byte
	copy(token[:], r.Token)
	return pendingFriendRequest{requestedName: r.RequestedName, message: r.Message, token: token,
		requesterChar: r.RequesterChar, requesterAccount: r.RequesterAccount, requesterAccountID: r.RequesterAccountID,
		targetChar: r.TargetChar, targetAccount: r.TargetAccount}
}

func storedFromPending(r pendingFriendRequest) database.FriendRequestRow {
	return database.FriendRequestRow{RequesterAccountID: r.requesterAccountID, RequesterChar: r.requesterChar,
		RequesterAccount: r.requesterAccount, TargetChar: r.targetChar, TargetAccount: r.targetAccount,
		RequestedName: r.requestedName, Message: r.message, Token: r.token[:]}
}

func (w *worldSession) incomingRequests() ([]pendingFriendRequest, error) {
	if err := w.validateSocialOwner(); err != nil {
		return nil, err
	}
	if w.store == nil {
		var out []pendingFriendRequest
		for _, r := range onlineFriendRequests.list(w.role.Name) {
			if r.targetChar == w.peer.name && r.targetAccount == w.peer.accountName {
				out = append(out, r)
			}
		}
		return out, nil
	}
	ctx, cancel := context.WithTimeout(context.Background(), friendWriteTimeout)
	defer cancel()
	rs, err := w.store.PendingFriendRequests(ctx, w.role.Name)
	if err != nil {
		return nil, err
	}
	out := make([]pendingFriendRequest, 0, len(rs))
	for _, r := range rs {
		if r.TargetChar == w.peer.name && r.TargetAccount == w.peer.accountName {
			out = append(out, pendingFromStorage(r))
		}
	}
	return out, nil
}

func (w *worldSession) requestMatches(r pendingFriendRequest, name string, outgoing bool) bool {
	if name == "" {
		return false
	}
	char, account := r.requesterChar, r.requesterAccount
	if outgoing {
		char, account = r.targetChar, r.targetAccount
	}
	if name == char || name == account {
		return true
	}
	if w.store != nil {
		ctx, cancel := context.WithTimeout(context.Background(), friendWriteTimeout)
		defer cancel()
		record, err := w.store.DevelopmentAccount(ctx, account)
		if err != nil || (!outgoing && record != r.requesterAccountID) {
			return false
		}
		club, err := w.store.AdventureNameOfAccount(ctx, record)
		return err == nil && club != "" && name == club
	}
	peer, err := w.resolveFriendIdentity(char, account, 0)
	return err == nil && peer != nil && name == peer.adventureName
}

// 官服1432首块是发起者冒险团名，第二块是备注，不能用备注授权接受。
func (w *worldSession) selectIncomingRequest(names [2]string) (pendingFriendRequest, bool, error) {
	rs, err := w.incomingRequests()
	if err != nil {
		return pendingFriendRequest{}, false, err
	}
	var selected pendingFriendRequest
	count := 0
	for _, r := range rs {
		if w.requestMatches(r, names[0], false) {
			selected, count = r, count+1
		}
	}
	if count > 1 {
		return pendingFriendRequest{}, false, fmt.Errorf("接受好友申请存在歧义")
	}
	if count == 1 {
		return selected, true, nil
	}
	return pendingFriendRequest{}, false, nil
}

// 拒绝和取消均按请求中的对方身份查找，不能消费目标队列首条。
// flag 的方向语义未确证，因此按授权身份与名字唯一命中；同时命中入/出两方向时拒绝。
func (w *worldSession) refuseFriendRequest(name string) (bool, error) {
	if w == nil || w.peer == nil || w.role.Name == "" || name == "" {
		return false, fmt.Errorf("拒绝好友申请缺少会话或名字")
	}
	incoming, err := w.incomingRequests()
	if err != nil {
		return false, err
	}
	type candidate struct {
		target  string
		request pendingFriendRequest
	}
	var matches []candidate
	for _, r := range incoming {
		if w.requestMatches(r, name, false) {
			matches = append(matches, candidate{w.role.Name, r})
		}
	}
	if w.store != nil {
		ctx, cancel := context.WithTimeout(context.Background(), friendWriteTimeout)
		rs, err := w.store.OutgoingFriendRequests(ctx, w.account)
		cancel()
		if err != nil {
			return false, err
		}
		for _, r := range rs {
			p := pendingFromStorage(r)
			if w.requestMatches(p, name, true) {
				matches = append(matches, candidate{r.TargetChar, p})
			}
		}
	} else {
		onlineFriendRequests.mu.RLock()
		var outgoing []candidate
		for target, rs := range onlineFriendRequests.byTarget {
			for _, r := range rs {
				if r.requesterChar == w.role.Name && r.requesterAccount == w.peer.accountName &&
					(w.account == 0 || r.requesterAccountID == w.account) {
					outgoing = append(outgoing, candidate{target, r})
				}
			}
		}
		onlineFriendRequests.mu.RUnlock()
		for _, r := range outgoing {
			if w.requestMatches(r.request, name, true) {
				matches = append(matches, r)
			}
		}
	}
	if len(matches) != 1 {
		return false, fmt.Errorf("拒绝/取消申请未唯一命中: %d", len(matches))
	}
	m := matches[0]
	if w.store != nil {
		ctx, cancel := context.WithTimeout(context.Background(), friendWriteTimeout)
		defer cancel()
		found, err := w.store.ResolveFriendRequest(ctx, storedFromPending(m.request), database.FriendKey{
			AccountID: w.account, Char: w.role.Name, Account: w.peer.accountName, Adventure: w.peer.adventureName}, false, "")
		if err != nil || !found {
			return false, err
		}
	}
	onlineFriendRequests.remove(m.target, m.request)
	return true, nil
}

func (w *worldSession) sendFriendLists(to *lanPeer, owner string, role int64) ([]byte, error) {
	session, err := w.socialPeerSession(to, owner, role)
	if err != nil {
		return nil, err
	}
	list := session.friendList()
	if err := to.send(0, 1364, list); err != nil {
		return nil, err
	}
	if friendOnlineFormEnabled {
		for _, online := range session.friendOnlineLists() {
			if err := to.send(0, 1364, online); err != nil {
				return nil, err
			}
		}
	}
	return list, nil
}

func (w *worldSession) requestNoticesForPeer(to *lanPeer, owner string) error {
	if to == nil {
		return fmt.Errorf("社交通知缺少目标连接")
	}
	session, err := w.socialPeerSession(to, owner, to.roleID)
	if err != nil {
		return err
	}
	body, err := session.friendRequestList()
	if err != nil {
		return err
	}
	return to.send(0, 1365, body)
}

func (w *worldSession) outgoingRequests() ([]pendingFriendRequest, error) {
	if err := w.validateSocialOwner(); err != nil {
		return nil, err
	}
	if w.store != nil {
		ctx, cancel := context.WithTimeout(context.Background(), friendWriteTimeout)
		defer cancel()
		account := w.account
		if account == 0 {
			a, err := w.store.DevelopmentAccount(ctx, w.peer.accountName)
			if err != nil {
				return nil, err
			}
			account = a
		}
		rs, err := w.store.OutgoingFriendRequests(ctx, account)
		if err != nil {
			return nil, err
		}
		out := make([]pendingFriendRequest, 0, len(rs))
		for _, r := range rs {
			out = append(out, pendingFromStorage(r))
		}
		return out, nil
	}
	onlineFriendRequests.mu.RLock()
	defer onlineFriendRequests.mu.RUnlock()
	var out []pendingFriendRequest
	for _, rs := range onlineFriendRequests.byTarget {
		for _, r := range rs {
			if r.requesterAccount == w.peer.accountName && (w.peer.accountName != "" || r.requesterChar == w.peer.name) &&
				(w.account == 0 || r.requesterAccountID == w.account) {
				out = append(out, r)
			}
		}
	}
	sort.Slice(out, func(i, j int) bool { return out[i].targetChar < out[j].targetChar })
	return out, nil
}

// requestCounterpart 返回对方角色的（冒险团名, 资料档）。store 可用时以库为真源：
// 账号名 → 账号 id → 冒险团名 + 角色列表（按角色名命中），Level/Profession/转职取自
// 角色状态，名声取装备名声。账号不存在报 errFriendRequestCounterpartMissing。
func (w *worldSession) requestCounterpart(char, account string) (string, protocol.FriendRequestProfile, error) {
	var profile protocol.FriendRequestProfile
	if w.store != nil {
		ctx, cancel := context.WithTimeout(context.Background(), friendWriteTimeout)
		defer cancel()
		a, err := w.store.DevelopmentAccount(ctx, account)
		if errors.Is(err, database.ErrNotFound) {
			return "", profile, fmt.Errorf("%w: %s", errFriendRequestCounterpartMissing, char)
		}
		if err != nil {
			return "", profile, err
		}
		club, err := w.store.AdventureNameOfAccount(ctx, a)
		if err != nil {
			return "", profile, err
		}
		roles, err := w.store.Characters(ctx, a)
		if err != nil {
			return "", profile, err
		}
		for _, role := range roles {
			if role.Name != char {
				continue
			}
			var state character.State
			if err = json.Unmarshal(role.State, &state); err != nil {
				return "", profile, err
			}
			adv, err := state.WireAdvancement()
			if err != nil {
				return "", profile, err
			}
			service := w.characters
			if service == nil {
				service = &character.Service{}
			}
			fame, err := service.EquipmentFame(role.State)
			if err != nil {
				return "", profile, err
			}
			profile = protocol.FriendRequestProfile{Level: uint16(state.Level), Profession: role.Profession, Advancement: adv, Fame: fame}
			return club, profile, nil
		}
		return "", profile, fmt.Errorf("%w: %s", errFriendRequestCounterpartMissing, char)
	}
	peer, err := w.resolveFriendIdentity(char, account, 0)
	if err != nil {
		return "", profile, err
	}
	if peer == nil {
		return "", profile, nil
	}
	hub := w.hub
	onlinePeers.mu.RLock()
	if e := onlinePeers.entries[peer]; e != nil {
		hub = e.hub
	}
	onlinePeers.mu.RUnlock()
	body := hub.basicInfo(peer)
	// 仅解析服务端自己生成的 mode0 USERINFO；此处没有 wire actor 到 DB id 的转换。
	if len(body) >= 174 && body[0] == 0 {
		n := int(binary.LittleEndian.Uint32(body[167:171]))
		if n <= len(body)-174 {
			off := 171 + n
			profile = protocol.FriendRequestProfile{Level: uint16(body[off+2]), Profession: body[off], Advancement: body[off+1], Fame: binary.LittleEndian.Uint32(body[133:137])}
		}
	}
	return peer.adventureName, profile, nil
}

func (w *worldSession) friendRequestList() ([]byte, error) {
	incoming, err := w.incomingRequests()
	if err != nil {
		return nil, err
	}
	outgoing, err := w.outgoingRequests()
	if err != nil {
		return nil, err
	}
	entries := make([]protocol.FriendRequestListEntry, 0, len(incoming)+len(outgoing))
	for direction, rs := range [][]pendingFriendRequest{incoming, outgoing} {
		for _, r := range rs {
			char, account := r.requesterChar, r.requesterAccount
			if direction == 1 {
				char, account = r.targetChar, r.targetAccount
			}
			club, profile, err := w.requestCounterpart(char, account)
			if errors.Is(err, errFriendRequestCounterpartMissing) {
				// 离线账号仍可渲染，但账号下的角色被删的申请要过滤：区分两种缺失。
				if w.store != nil && account != "" {
					ctx, cancel := context.WithTimeout(context.Background(), friendWriteTimeout)
					_, accountErr := w.store.DevelopmentAccount(ctx, account)
					cancel()
					if accountErr == nil {
						continue
					}
					if !errors.Is(accountErr, database.ErrNotFound) {
						return nil, accountErr
					}
					if r.requesterAccountID > 0 {
						continue
					}
				}
				club = account
				profile = protocol.FriendRequestProfile{}
				err = nil
			}
			if err != nil {
				return nil, err
			}
			entries = append(entries, protocol.FriendRequestListEntry{Outgoing: direction == 1, Adventure: club, Message: r.message, Character: char, Token: r.token, Profile: profile})
		}
	}
	return protocol.AccountFriendRequestList(entries)
}
