// [115US-NEW:social-friend] 二开新增（上游基线无此文件）
package main

import (
	"context"
	"dfolan/internal/database"
	"dfolan/internal/game/protocol"
	"encoding/binary"
	"fmt"
	"log"
	"sort"
	"strings"
	"sync"
	"sync/atomic"
	"time"
)

// friendOnlineFormEnabled 控制是否补发「在线形态」1364（internal/game/protocol/social_friend115.go 的 AccountFriendInfoOnline）。
//
// 现依据（对在用客户端 D:\client\DFO\DFO.exe 的 capstone 反汇编）：
//   - NOTI1364 handler = 0x1452C4890，NOTI1365 handler = 0x1452C5370；
//   - 读取序证实：好友列表要显示「在线」必须发在线形态 1364
//     （01 01 00 01 …）；旧形态（01 <00×12> 名…）只落在离线渲染分支。
//     即「在线形态是客户端在线渲染分支的入口」。
const friendOnlineFormEnabled = true

// 匹配方式（matched_by 日志字段取值）。
const (
	// matchCharName 是关键词精确等于在线角色名。
	matchCharName = "char_name"
	// matchAdventureName 是关键词精确等于在线冒险团名（账号代表名）——加好友名字块
	// （块0 = 对方冒险团名）的权威匹配维度。
	matchAdventureName = "adventure_name"
	// matchAccountName 是关键词精确等于在线账号名（登录名）——保留的兜底维度。
	matchAccountName = "account_name"
	// matchActor 是交易按 actor 命中（不涉及名字块）。
	matchActor = "actor"
)

// 「把指向某个玩家的请求转达给目标玩家」的投递层。
//
// 官服双机抓包实证：加好友转达 = 被添加者收一条 01 00 形态的 NOTI1365，目标由请求体里
// 的好友名字块指定；op1396 REMOTE_PEER_PACKET 全部是 c2s、从不 s2c，不是好友/交易转达
// 通道。交易 CMD24 体只有 4 字节状态、不含目标，目标只能从上下文取（见 relayTrade）。

// 转达匹配的三个范围，用于结构化日志的 scope 字段。
const (
	// scopeScene 是同场景可见连接（hub 既有可见性规则）。
	scopeScene = "scene"
	// scopeHub 是 hub 里所有已连接玩家（跨场景回退，仅按角色名/actor 只读匹配）。
	scopeHub = "hub"
	// scopeGlobal 是进程级全局在线目录（同场景与本 hub 都没有时，跨 hub/频道回退）。
	scopeGlobal = "global"
)

// handoffResult 是一次「转达投递」的匹配结果，供调用方落结构化日志。
type handoffResult struct {
	// name 是命中的目标关键词原文：加好友 = 名字块里的名字，交易 = 命中连接的角色名。
	name string
	// blockIndex 是命中的名字块下标（0..3）；交易按 actor 匹配、没有名字块，恒为 -1。
	blockIndex int
	// matchedBy 是命中维度；交易命中恒为 matchActor；未命中为空。
	matchedBy string
	// scope 是命中所在的范围：scopeScene / scopeHub / scopeGlobal；未命中为空。
	scope string
	// channel 是命中目标所在的频道（有命中时记录，未命中为 0）。
	channel uint32
	// notice 是实际下发的通知体；未命中为 nil。
	notice []byte
	// delivered 是投递成功的连接数。
	delivered int
	// candidate 表示请求里是否存在可比较的候选。
	candidate bool
	// token 是本次加好友申请的 4B 请求 token。
	token [4]byte
	// targetChar / targetAccount 是命中目标的角色名与账号名（未命中为空）。
	targetChar    string
	targetAccount string
	// onlineSkipped 表示本次接受好友流程因 friendOnlineFormEnabled=false 而未补发在线形态
	// 1364，供调用方落 friend_online_form_skipped 事件。
	onlineSkipped bool
}

// hopTargets 返回与 p 同场景可见的对端快照（复用 hub 的既有可见性规则）。
func (w *worldSession) hopTargets() []*lanPeer {
	if w == nil || w.hub == nil || w.peer == nil {
		return nil
	}
	return w.hub.shared(w.peer)
}

// matchPeerByName 在 peers 里按名字块匹配目标。每个非空名字块依次拿去比较：
// 先精确匹配（同一块里角色名优先于冒险团名、冒险团名优先于账号名），全部不中再按
// 大小写不敏感兜底。空串与发起者本人（角色名）跳过，避免把请求投给自己。
func matchPeerByName(names [4]string, selfName string, self *lanPeer, peers []*lanPeer) (*lanPeer, string, int, string) {
	if target, name, idx, by := matchPeerByNamePass(names, selfName, self, peers, true); target != nil {
		return target, name, idx, by
	}
	return matchPeerByNamePass(names, selfName, self, peers, false)
}

func matchPeerByNamePass(names [4]string, selfName string, self *lanPeer, peers []*lanPeer, exact bool) (*lanPeer, string, int, string) {
	for i, name := range names {
		if name == "" || nameMatches(name, selfName, exact) {
			continue
		}
		for _, o := range peers {
			if o == nil || o == self || o.send == nil {
				continue
			}
			if nameMatches(name, o.name, exact) {
				return o, name, i, matchKind(matchCharName, exact)
			}
			if nameMatches(name, o.adventureName, exact) {
				return o, name, i, matchKind(matchAdventureName, exact)
			}
			if nameMatches(name, o.accountName, exact) {
				return o, name, i, matchKind(matchAccountName, exact)
			}
		}
	}
	return nil, "", -1, ""
}

func nameMatches(name, candidate string, exact bool) bool {
	if candidate == "" {
		return false
	}
	if exact {
		return name == candidate
	}
	return strings.EqualFold(name, candidate)
}

func matchKind(base string, exact bool) string {
	if exact {
		return base
	}
	return base + "_ci"
}

// findPeerByActor 在 peers 里按 actor 找目标连接；找不到返回 nil。
func findPeerByActor(actor uint16, self *lanPeer, peers []*lanPeer) *lanPeer {
	for _, o := range peers {
		if o == nil || o == self || o.send == nil || o.actorID != actor {
			continue
		}
		return o
	}
	return nil
}

// findGlobalPeerByName 在进程级全局在线目录里按名字块匹配目标。
func findGlobalPeerByName(names [4]string, selfName string, self *lanPeer) (*lanPeer, string, int, uint32, string) {
	if target, name, idx, channel, by := findGlobalPeerByNamePass(names, selfName, self, true); target != nil {
		return target, name, idx, channel, by
	}
	return findGlobalPeerByNamePass(names, selfName, self, false)
}

func findGlobalPeerByNamePass(names [4]string, selfName string, self *lanPeer, exact bool) (*lanPeer, string, int, uint32, string) {
	for i, name := range names {
		if name == "" || nameMatches(name, selfName, exact) {
			continue
		}
		var byChar, byAdventure, byAccount []onlineEntry
		if exact {
			byChar = onlinePeers.lookupByName(name, self)
			byAdventure = onlinePeers.lookupByAdventureName(name, self)
			byAccount = onlinePeers.lookupByAccountName(name, self)
		} else {
			byChar = onlinePeers.lookupCharNameFold(name, self)
			byAdventure = onlinePeers.lookupAdventureNameFold(name, self)
			byAccount = onlinePeers.lookupAccountNameFold(name, self)
		}
		if len(byChar) > 0 {
			return byChar[0].peer, name, i, byChar[0].channel, matchKind(matchCharName, exact)
		}
		if len(byAdventure) > 0 {
			return byAdventure[0].peer, name, i, byAdventure[0].channel, matchKind(matchAdventureName, exact)
		}
		if len(byAccount) > 0 {
			return byAccount[0].peer, name, i, byAccount[0].channel, matchKind(matchAccountName, exact)
		}
	}
	return nil, "", -1, 0, ""
}

// relayFriendAdd 把 CMD1431「加好友」申请转达给被添加者（全块参与匹配的旧路径，保留给
// 诊断对照）；生产路径走 relayFriendAddTarget。
func (w *worldSession) relayFriendAdd(names [4]string) (handoffResult, error) {
	return w.relayFriendAddMatched(names, names)
}

// 1431首块是目标，第二块是申请文本，末块是发起者角色资料，不能参与路由。
func (w *worldSession) relayFriendAddTarget(names [4]string) (handoffResult, error) {
	return w.relayFriendAddMatched(names, [4]string{names[0]})
}

func (w *worldSession) relayFriendAddMatched(names, targets [4]string) (handoffResult, error) {
	token := newFriendRequestToken()
	res := handoffResult{blockIndex: -1, token: token}
	if w == nil || w.role.ID == 0 || w.hub == nil || w.peer == nil || w.peer.send == nil {
		return res, nil
	}
	for _, n := range targets {
		if n != "" && n != w.role.Name {
			res.candidate = true
			break
		}
	}
	if !res.candidate {
		return res, nil
	}
	deliver := func(target *lanPeer, name string, idx int, by, scope string, channel uint32) (handoffResult, error) {
		res.name, res.blockIndex, res.matchedBy, res.scope, res.channel = name, idx, by, scope, channel
		res.targetChar, res.targetAccount = target.name, target.accountName
		res.token = token
		req := pendingFriendRequest{
			requester:          w.peer,
			requestedName:      name,
			message:            names[1],
			token:              token,
			requesterChar:      w.role.Name,
			requesterAccount:   w.peer.accountName,
			requesterAccountID: w.account,
			targetChar:         target.name,
			targetAccount:      target.accountName,
		}
		// 两端文本及角色资料必须可被reader消费，避免写入无法恢复的申请。
		for _, identity := range [][2]string{{w.role.Name, w.peer.accountName}, {target.name, target.accountName}} {
			club, profile, err := w.requestCounterpart(identity[0], identity[1])
			if err != nil {
				return res, err
			}
			if _, err = protocol.AccountFriendRequestList([]protocol.FriendRequestListEntry{{Adventure: club, Message: names[1], Character: identity[0], Token: token, Profile: profile}}); err != nil {
				return res, err
			}
		}
		// 先持久化，失败不向任何一方发送申请成功。
		if err := w.persistFriendRequest(req); err != nil {
			return res, err
		}
		onlineFriendRequests.record(target.name, req)
		session := &worldSession{peer: target, role: database.Character{ID: target.roleID, Name: target.name}, store: w.store, hub: w.hub, characters: w.characters}
		notice, err := session.friendRequestList()
		if err != nil {
			return res, err
		}
		res.notice = notice
		if err := target.send(0, 1365, notice); err != nil {
			return res, err
		}
		res.delivered = 1
		return res, nil
	}
	// 先在同场景可见连接里按名字匹配。
	if target, name, idx, by := matchPeerByName(targets, w.role.Name, w.peer, w.hopTargets()); target != nil {
		return deliver(target, name, idx, by, scopeScene, 0)
	}
	// 同场景找不到：退到 hub 全部已连接连接，仍按名字匹配。
	if target, name, idx, by := matchPeerByName(targets, w.role.Name, w.peer, w.hub.allPeers()); target != nil {
		return deliver(target, name, idx, by, scopeHub, 0)
	}
	// 本 hub 也没有：退到进程级全局在线目录（跨 hub/频道回退）。
	if target, name, idx, channel, by := findGlobalPeerByName(targets, w.role.Name, w.peer); target != nil {
		return deliver(target, name, idx, by, scopeGlobal, channel)
	}
	return res, nil
}

// relayTrade 把 op17 STATE_ITEMTRADE 转达给交易对手：官服双机抓包里 op17 是对交易双方
// 广播的，故发起者本机回执之外还必须给对手发同一份 notice。目标取本连接最近一次 CMD10
// 选中的对端 actor；匹配范围同加好友（同场景 → hub 全量 → 进程级目录，按 actor）。
func (w *worldSession) relayTrade(partnerActor uint16, notice []byte) (handoffResult, error) {
	res := handoffResult{blockIndex: -1}
	if w == nil || w.hub == nil || w.peer == nil || partnerActor == 0 || len(notice) == 0 {
		return res, nil
	}
	res.candidate = true
	if target := findPeerByActor(partnerActor, w.peer, w.hopTargets()); target != nil {
		res.name, res.matchedBy, res.scope, res.notice = target.name, matchActor, scopeScene, notice
		if err := target.send(0, 17, notice); err != nil {
			return res, err
		}
		res.delivered = 1
		return res, nil
	}
	if target := findPeerByActor(partnerActor, w.peer, w.hub.allPeers()); target != nil {
		res.name, res.matchedBy, res.scope, res.notice = target.name, matchActor, scopeHub, notice
		if err := target.send(0, 17, notice); err != nil {
			return res, err
		}
		res.delivered = 1
		return res, nil
	}
	if target, channel := findGlobalPeerByActor(partnerActor, w.peer); target != nil {
		res.name, res.matchedBy, res.scope, res.notice, res.channel = target.name, matchActor, scopeGlobal, notice, channel
		if err := target.send(0, 17, notice); err != nil {
			return res, err
		}
		res.delivered = 1
		return res, nil
	}
	return res, nil
}

// newFriendRequestToken 生成一个 4B 加好友请求 token：以 unix 秒为基准并在同秒内递增，
// 防止重复申请 token 相同。同一次申请的回执与入站共用该值。
var friendRequestSequence uint32

func newFriendRequestToken() [4]byte {
	var t [4]byte
	for {
		previous := atomic.LoadUint32(&friendRequestSequence)
		next := uint32(time.Now().Unix())
		if next <= previous {
			next = previous + 1
		}
		if atomic.CompareAndSwapUint32(&friendRequestSequence, previous, next) {
			binary.LittleEndian.PutUint32(t[:], next)
			return t
		}
	}
}

// friendRef 是一名玩家的账号/角色名快照，用于内存好友关系与 1364 列表构造。
type friendRef struct {
	account string
	char    string
	// club 是该玩家的冒险团名快照。它是 1364 列表首块的权威显示值；未知时为空 ——
	// displayName 不再退回账号名。
	club string
	// memo 是持有该快照的一侧为这个好友设的备注（CMD1435 写库），即 1364 第二个名字块。
	memo string
}

// key 返回好友关系检索键：优先角色名，无角色名时退回账号名。
func (f friendRef) key() string {
	if f.char != "" {
		return f.char
	}
	return f.account
}

// displayName 返回 1364 列表里代表该玩家的名字 = 冒险团名；未设置时按官方行为退回
// 角色名/账号名，都未知时返回空串。
func (f friendRef) displayName() string {
	if f.club == "" {
		if f.char != "" {
			return f.char
		}
		return f.account
	}
	return f.club
}

// friendOnline 判断好友当前是否在线：查进程内在线目录（不查库、不跨进程）。
func friendOnline(f friendRef) bool {
	return onlinePeers.isOnline(f.account, f.club, f.char)
}

// friendRegistry 是进程级内存好友关系缓存，真源是 database.account_friends。
type friendRegistry struct {
	mu      sync.RWMutex
	byOwner map[string][]friendRef
}

func newFriendRegistry() *friendRegistry {
	return &friendRegistry{byOwner: map[string][]friendRef{}}
}

// onlineFriends 是进程级单例好友关系表。
var onlineFriends = newFriendRegistry()

// link 幂等地记下 owner 的好友 f。
func (r *friendRegistry) link(owner string, f friendRef) {
	if r == nil || owner == "" || f.key() == "" || owner == f.key() {
		return
	}
	r.mu.Lock()
	defer r.mu.Unlock()
	for _, e := range r.byOwner[owner] {
		if e.key() == f.key() {
			return
		}
	}
	r.byOwner[owner] = append(r.byOwner[owner], f)
}

// list 返回 owner 的好友快照（拷贝）。
func (r *friendRegistry) list(owner string) []friendRef {
	if r == nil || owner == "" {
		return nil
	}
	r.mu.RLock()
	defer r.mu.RUnlock()
	return append([]friendRef(nil), r.byOwner[owner]...)
}

// unlink 摘掉 owner 名下 key 匹配的好友（幂等）。
func (r *friendRegistry) unlink(owner, key string) {
	if r == nil || owner == "" || key == "" {
		return
	}
	r.mu.Lock()
	defer r.mu.Unlock()
	cur := r.byOwner[owner]
	if len(cur) == 0 {
		return
	}
	kept := make([]friendRef, 0, len(cur))
	for _, e := range cur {
		if e.key() == key {
			continue
		}
		kept = append(kept, e)
	}
	if len(kept) == 0 {
		delete(r.byOwner, owner)
		return
	}
	r.byOwner[owner] = kept
}

// setMemo 更新 owner 名下某个好友的备注（按 key / 冒险团名 / 账号名任一命中）。
func (r *friendRegistry) setMemo(owner, name, memo string) {
	if r == nil || owner == "" || name == "" {
		return
	}
	r.mu.Lock()
	defer r.mu.Unlock()
	list := r.byOwner[owner]
	for i := range list {
		f := &list[i]
		if f.key() == name || (f.club != "" && f.club == name) || (f.account != "" && f.account == name) {
			f.memo = memo
		}
	}
}

// removeFriend 处理 CMD1433 删除好友：把「本机 ↔ 名字匹配到的好友」双向摘掉。
// 真源是存储（先删库，失败则不改内存）；返回被删好友的显示名。
func (w *worldSession) removeFriend(name string) (string, bool) {
	if w == nil || w.peer == nil {
		return "", false
	}
	name = strings.TrimSpace(name)
	if name == "" {
		return "", false
	}
	self := friendRef{account: w.peer.accountName, char: w.role.Name, club: w.peer.adventureName}
	owner := self.key()
	if owner == "" {
		return "", false
	}
	var (
		target    friendRef
		matched   bool
		targetKey string
	)
	for _, f := range onlineFriends.list(owner) {
		if f.key() == name || (f.club != "" && f.club == name) || (f.account != "" && f.account == name) {
			target, matched, targetKey = f, true, f.key()
			break
		}
	}
	if !matched {
		targetKey = name
	}
	display := target.displayName()
	if display == "" {
		display = target.club
	}
	// 真源是存储：先删库（双向），失败则不改内存，避免两边不一致。
	if w.store != nil && w.account != 0 {
		ctx, cancel := context.WithTimeout(context.Background(), friendWriteTimeout)
		defer cancel()
		me := database.FriendKey{AccountID: w.account, Char: self.char, Account: self.account, Adventure: self.club}
		other := database.FriendKey{Char: target.char, Account: target.account, Adventure: target.club}
		if other.Char == "" && other.Account == "" {
			// 内存里没定位到该好友：上行给的名字可能是 角色名 / 账号名 / 冒险团名 之一
			//（日志实证 CMD1433 常用冒险团名），三个字段都填上，让正边按任一命中。
			other = database.FriendKey{Char: name, Account: name, Adventure: name}
		}
		deleted, found, err := w.store.RemoveFriendResolved(ctx, me, other)
		if err != nil || !found {
			return "", false
		}
		target = friendRef{char: deleted.Char, account: deleted.Account, club: deleted.Adventure}
		targetKey, display, matched = target.key(), target.displayName(), true
	}
	if !matched {
		return "", false
	}
	onlineFriends.unlink(owner, targetKey)
	if targetKey != "" && targetKey != owner {
		onlineFriends.unlink(targetKey, owner)
	}
	if display == "" {
		display = name
	}
	return display, true
}

// setFriendInfo 处理 CMD1435：把「我看该好友」的备注与分组写库（只改本机这一侧），
// 并同步内存快照的 memo，使随后的 1364 刷新立刻带上新备注。
func (w *worldSession) setFriendInfo(ctx context.Context, name, memo string, group int64) error {
	if w == nil || w.peer == nil || w.store == nil || w.account <= 0 || name == "" {
		return fmt.Errorf("好友备注缺少会话或持久化存储")
	}
	owner := database.FriendKey{
		AccountID: w.account,
		Char:      w.role.Name,
		Account:   w.peer.accountName,
		Adventure: w.peer.adventureName,
	}
	if err := w.store.SetFriendInfo(ctx, owner, name, memo, group); err != nil {
		return err
	}
	onlineFriends.setMemo(w.role.Name, name, memo)
	return nil
}

// pendingFriendRequest 是一条已转达、尚待被添加者处理的加好友申请。接受/拒绝时以服务端
// 登记的发起者为准（官服接受体里的名字不一定等于请求里填的名字）。
type pendingFriendRequest struct {
	message       string
	requester     *lanPeer
	requestedName string
	token         [4]byte

	// 以下字段用于持久化：发起者账号 id 只在转达时可得，重启后靠它写反向关系。
	requesterChar      string
	requesterAccount   string
	requesterAccountID int64
	targetChar         string
	targetAccount      string
}

// friendRequestStore 是进程级内存待处理申请缓存，键为被添加者角色名；真源是
// database.account_friend_requests。值是切片：同一个被添加者可同时收到多个发起者的申请。
type friendRequestStore struct {
	mu       sync.RWMutex
	byTarget map[string][]pendingFriendRequest
}

func newFriendRequestStore() *friendRequestStore {
	return &friendRequestStore{byTarget: map[string][]pendingFriendRequest{}}
}

// onlineFriendRequests 是进程级单例待处理申请表。
var onlineFriendRequests = newFriendRequestStore()

// record 记下 target 收到的一条申请。同一发起者（角色名 + 账号名）只保留最新一条。
func (s *friendRequestStore) record(target string, req pendingFriendRequest) {
	if s == nil || target == "" {
		return
	}
	if req.requester == nil && req.requesterChar == "" && req.requesterAccount == "" {
		return
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	cur := s.byTarget[target]
	for i := range cur {
		if cur[i].requesterChar == req.requesterChar && cur[i].requesterAccount == req.requesterAccount {
			cur[i] = req
			s.byTarget[target] = cur
			return
		}
	}
	s.byTarget[target] = append(cur, req)
}

// list 返回 target 当前的全部待处理申请（拷贝）。
func (s *friendRequestStore) list(target string) []pendingFriendRequest {
	if s == nil || target == "" {
		return nil
	}
	s.mu.RLock()
	defer s.mu.RUnlock()
	return append([]pendingFriendRequest(nil), s.byTarget[target]...)
}

// take 取出并删除 target 的第一条待处理申请；不存在返回 false。
func (s *friendRequestStore) take(target string) (pendingFriendRequest, bool) {
	if s == nil || target == "" {
		return pendingFriendRequest{}, false
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	cur := s.byTarget[target]
	if len(cur) == 0 {
		return pendingFriendRequest{}, false
	}
	req := cur[0]
	if len(cur) == 1 {
		delete(s.byTarget, target)
	} else {
		s.byTarget[target] = cur[1:]
	}
	return req, true
}

// remove 从 target 名下摘掉与 selected 同发起者且 token 相同的那条申请（幂等）。
// 用于 CMD1432 接受成功后精确清理：不能 take（那会误删其他发起者的申请）。
func (s *friendRequestStore) remove(target string, selected pendingFriendRequest) {
	if s == nil || target == "" {
		return
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	cur := s.byTarget[target]
	for i, r := range cur {
		if r.requesterChar == selected.requesterChar && r.requesterAccount == selected.requesterAccount && r.token == selected.token {
			s.byTarget[target] = append(cur[:i:i], cur[i+1:]...)
			if len(s.byTarget[target]) == 0 {
				delete(s.byTarget, target)
			}
			return
		}
	}
}

// friendWriteTimeout 是好友读写存储时的超时；与投递一样不应无限等待。
const friendWriteTimeout = 5 * time.Second

// persistFriendRequest 把一条待处理申请写回存储（store/账号为空时只留在内存缓存）。
func (w *worldSession) persistFriendRequest(req pendingFriendRequest) error {
	if w == nil || w.store == nil || w.account == 0 || req.targetChar == "" {
		return nil
	}
	ctx, cancel := context.WithTimeout(context.Background(), friendWriteTimeout)
	defer cancel()
	return w.store.RecordFriendRequest(ctx, database.FriendRequestRow{
		RequesterAccountID: req.requesterAccountID,
		RequesterChar:      req.requesterChar,
		RequesterAccount:   req.requesterAccount,
		TargetChar:         req.targetChar,
		TargetAccount:      req.targetAccount,
		RequestedName:      req.requestedName,
		Message:            req.message,
		Token:              req.token[:],
	})
}

// consumeStoredFriendRequest 从存储取出并删除发给 targetChar 的待处理申请。
func (w *worldSession) consumeStoredFriendRequest(targetChar string) (pendingFriendRequest, bool, error) {
	if w == nil || w.store == nil || targetChar == "" {
		return pendingFriendRequest{}, false, nil
	}
	ctx, cancel := context.WithTimeout(context.Background(), friendWriteTimeout)
	defer cancel()
	r, ok, err := w.store.ConsumeFriendRequest(ctx, targetChar)
	if err != nil || !ok {
		return pendingFriendRequest{}, false, err
	}
	var token [4]byte
	copy(token[:], r.Token)
	return pendingFriendRequest{
		requestedName:      r.RequestedName,
		message:            r.Message,
		token:              token,
		requesterChar:      r.RequesterChar,
		requesterAccount:   r.RequesterAccount,
		requesterAccountID: r.RequesterAccountID,
		targetChar:         r.TargetChar,
		targetAccount:      r.TargetAccount,
	}, true, nil
}

// consumeFriendRequest 消费发给当前角色的待处理申请：内存缓存与存储各删一次（幂等），
// 供 CMD1434 拒绝/取消使用。
func (w *worldSession) consumeFriendRequest() error {
	if w == nil || w.role.Name == "" {
		return nil
	}
	onlineFriendRequests.take(w.role.Name)
	if w.store == nil || w.account == 0 {
		return nil
	}
	ctx, cancel := context.WithTimeout(context.Background(), friendWriteTimeout)
	defer cancel()
	_, _, err := w.store.ConsumeFriendRequest(ctx, w.role.Name)
	return err
}

// persistFriendship 把本次接受建立的双向关系写入存储。对端账号 id 优先取待处理申请
// 里登记的发起者账号 id，其次按在线对端连接的角色 id 反查；都取不到时只保留内存关系。
func (w *worldSession) persistFriendship(pend pendingFriendRequest, havePending bool, friendPeer *lanPeer, self, friend friendRef) error {
	if w == nil || w.store == nil || w.account == 0 {
		return nil
	}
	friendAccountID := int64(0)
	if havePending {
		friendAccountID = pend.requesterAccountID
	}
	if friendAccountID <= 0 && friendPeer != nil && friendPeer.roleID > 0 {
		ctx, cancel := context.WithTimeout(context.Background(), friendWriteTimeout)
		defer cancel()
		id, err := w.store.DevelopmentCharacterAccount(ctx, friendPeer.roleID)
		if err != nil {
			return err
		}
		friendAccountID = id
	}
	if friendAccountID <= 0 {
		return nil
	}
	ctx, cancel := context.WithTimeout(context.Background(), friendWriteTimeout)
	defer cancel()
	return w.store.AddFriend(ctx,
		database.FriendKey{AccountID: w.account, Char: self.char, Account: self.account, Adventure: self.club},
		database.FriendKey{AccountID: friendAccountID, Char: friend.char, Account: friend.account, Adventure: friend.club})
}

// loadFriends 在进入世界时把该账号持久化的好友关系与待处理申请装入进程内缓存。
// store 为空时为 no-op；失败由调用方决定是否阻断（进世界路径不阻断，仅记日志）。
func (w *worldSession) loadFriends(ctx context.Context) error {
	if w == nil || w.store == nil || w.account == 0 || w.role.Name == "" {
		return nil
	}
	owner := w.role.Name
	friends, err := w.store.ListFriends(ctx, w.account)
	if err != nil {
		return err
	}
	// 真源装载为完整替换，防止旧缓存中被删除的好友在重登后复活。
	onlineFriends.mu.Lock()
	delete(onlineFriends.byOwner, owner)
	onlineFriends.mu.Unlock()
	for _, f := range friends {
		// club = 好友的冒险团名；库里为空就保持空 —— 不用账号名顶替。
		// memo = 本机为该好友设的备注，即 1364 每条记录的第二个名字块。
		onlineFriends.link(owner, friendRef{club: f.Adventure, account: f.Account, char: f.Char, memo: f.Memo})
	}
	requests, err := w.store.PendingFriendRequests(ctx, owner)
	if err != nil {
		return err
	}
	onlineFriendRequests.mu.Lock()
	delete(onlineFriendRequests.byTarget, owner)
	onlineFriendRequests.mu.Unlock()
	for _, r := range requests {
		var token [4]byte
		copy(token[:], r.Token)
		onlineFriendRequests.record(owner, pendingFriendRequest{
			requestedName:      r.RequestedName,
			message:            r.Message,
			token:              token,
			requesterChar:      r.RequesterChar,
			requesterAccount:   r.RequesterAccount,
			requesterAccountID: r.RequesterAccountID,
			targetChar:         r.TargetChar,
			targetAccount:      r.TargetAccount,
		})
	}
	return nil
}

// resolveFriendPeer 按单个名字在当前可见范围、本 hub、全局在线目录三级里匹配对端连接。
func (w *worldSession) resolveFriendPeer(name string) (*lanPeer, string, string, string, uint32) {
	if w == nil || w.hub == nil || w.peer == nil || name == "" {
		return nil, "", "", "", 0
	}
	names := [4]string{name}
	if t, kw, _, by := matchPeerByName(names, w.role.Name, w.peer, w.hopTargets()); t != nil {
		w.hub.mu.Lock()
		ch := t.channel
		w.hub.mu.Unlock()
		return t, kw, by, scopeScene, ch
	}
	if t, kw, _, by := matchPeerByName(names, w.role.Name, w.peer, w.hub.allPeers()); t != nil {
		w.hub.mu.Lock()
		ch := t.channel
		w.hub.mu.Unlock()
		return t, kw, by, scopeHub, ch
	}
	if t, kw, _, ch, by := findGlobalPeerByName(names, w.role.Name, w.peer); t != nil {
		return t, kw, by, scopeGlobal, ch
	}
	return nil, "", "", "", 0
}

// acceptFriendCommitted 处理 CMD1432 接受好友；committed 回调在申请被消费之后、通知下发
// 之前调用（官方 ACK → 1365 空态 → 1364 列表的时序由此保持）。官服证据（B 机两次接受）：
//
//	c2s 1432 上行 → s2c 1432 应答 → s2c 1365 空态 → s2c 1364 好友列表
//	发起方（未上行）也在同一时刻收到 NOTI1365 空态 + NOTI1364 列表。
func (w *worldSession) acceptFriendCommitted(names [2]string, committed func() error) (handoffResult, error) {
	res := handoffResult{blockIndex: -1}
	if w == nil || w.hub == nil || w.peer == nil || w.peer.send == nil {
		return res, nil
	}
	selfChar := w.role.Name
	if selfChar == "" {
		selfChar = strings.TrimSpace(names[0])
	}
	self := friendRef{account: w.peer.accountName, char: selfChar, club: w.peer.adventureName}
	if self.key() == "" {
		return res, nil
	}
	var friendPeer *lanPeer
	var friend friendRef
	pend, havePending, err := w.selectIncomingRequest(names)
	if err != nil {
		return res, err
	}
	if !havePending {
		return res, nil
	}
	if havePending {
		friendPeer, err = w.resolveFriendIdentity(pend.requesterChar, pend.requesterAccount, pend.requesterAccountID)
		if err != nil {
			return res, err
		}
		friendChar, friendAccount := pend.requesterChar, pend.requesterAccount
		friendClub := ""
		if friendPeer != nil {
			if friendChar == "" {
				friendChar = friendPeer.name
			}
			if friendAccount == "" {
				friendAccount = friendPeer.accountName
			}
			friendClub = friendPeer.adventureName
		}
		if friendClub == "" && w.store != nil && pend.requesterAccountID > 0 {
			ctx, cancel := context.WithTimeout(context.Background(), friendWriteTimeout)
			friendClub, err = w.store.AdventureNameOfAccount(ctx, pend.requesterAccountID)
			cancel()
			if err != nil {
				return res, err
			}
		}
		friend = friendRef{account: friendAccount, char: friendChar, club: friendClub, memo: names[1]}
		res.matchedBy = "pending_request"
		res.name = pend.requestedName
	}
	if friend.key() == "" || friend.key() == self.key() {
		return res, nil
	}
	res.candidate = true
	// 好友边与申请删除同事务提交，避免写库失败时申请被提前消费。
	if w.store != nil {
		ctx, cancel := context.WithTimeout(context.Background(), friendWriteTimeout)
		found, err := w.store.ResolveFriendRequest(ctx, storedFromPending(pend), database.FriendKey{
			AccountID: w.account, Char: self.char, Account: self.account, Adventure: self.club}, true, names[1])
		cancel()
		if err != nil {
			return res, err
		}
		if !found {
			return res, nil
		}
	}
	onlineFriendRequests.remove(selfChar, pend)
	onlineFriends.link(self.key(), friend)
	onlineFriends.link(friend.key(), self)
	if committed != nil {
		if err := committed(); err != nil {
			return res, err
		}
	}
	// 官服接受后两侧都先收一条 NOTI1365 空态（把申请从申请列表里清掉），再收 1364 列表。
	if err := w.requestNoticesForPeer(w.peer, self.key()); err != nil {
		return res, err
	}
	selfList, err := w.sendFriendLists(w.peer, self.key(), w.role.ID)
	if err != nil {
		return res, err
	}
	res.notice, res.delivered = selfList, 1
	// 官服在接受后还会再下发一条 01 01 00 01 形态的列表（好友在线状态所在）。
	// 仅当对端此刻在线（查进程内在线目录）时下发在线形态；离线走旧形态。
	res.onlineSkipped = !friendOnlineFormEnabled
	if friendPeer != nil && friendPeer.send != nil {
		if err := w.requestNoticesForPeer(friendPeer, friend.key()); err != nil {
			return res, err
		}
		if _, err := w.sendFriendLists(friendPeer, friend.key(), friendPeer.roleID); err != nil {
			return res, err
		}
		res.delivered = 2
	}
	return res, nil
}

// 登录调用点保留切片接口，但只返回一帧完整双向列表。1365 reader 每帧先清空两个容器。
func (w *worldSession) pendingFriendRequestNotices() [][]byte {
	if w == nil || w.peer == nil || w.role.Name == "" {
		return nil
	}
	body, err := w.friendRequestList()
	if err != nil {
		// 登录计划以外层非空切片取消默认清空帧，nil 载荷由发送计划跳过。
		return [][]byte{nil}
	}
	return [][]byte{body}
}

// friendInfoEntriesFor 构造 1364 列表里的一条好友记录：[对端账号级名][本机为该好友设的备注]。
// 对端冒险团名与角色名都为空时不产出该条。
func friendInfoEntriesFor(other friendRef) []protocol.FriendInfoEntry {
	name := other.displayName()
	if name == "" {
		return nil
	}
	return []protocol.FriendInfoEntry{{Name: name, Memo: other.memo}}
}

// friendList 返回本会话当前的 1364 好友列表体：每个好友一条 [账号级名][我对他的备注]，
// 无好友时返回空态（8 字节）。
func (w *worldSession) friendList() []byte {
	if w.validateSocialOwner() != nil {
		return nil
	}
	self := friendRef{account: w.peer.accountName, char: w.role.Name, club: w.peer.adventureName}
	// 进程内注册表只是在线缓存；权威好友边在 SQLite，须在对方离线（或本进程重启后）也
	// 能投影出来。旧实现只渲染 onlineFriends，未装载时下发空 1364。
	friends := onlineFriends.list(self.key())
	byKey := make(map[string]friendRef, len(friends))
	for _, f := range friends {
		byKey[f.key()] = f
	}
	if w.store != nil && w.account > 0 {
		ctx, cancel := context.WithTimeout(context.Background(), friendWriteTimeout)
		stored, err := w.store.ListFriends(ctx, w.account)
		cancel()
		if err == nil {
			for _, f := range stored {
				ref := friendRef{account: f.Account, char: f.Char, club: f.Adventure, memo: f.Memo}
				if ref.club == "" && f.Account != "" {
					// 库里冒险团名为空：按账号名反查账号 id，再读其冒险团名；
					// 取不到就留空（不臆造）。
					if a, err := w.store.DevelopmentAccount(context.Background(), f.Account); err == nil {
						if club, err := w.store.AdventureNameOfAccount(context.Background(), a); err == nil {
							ref.club = club
						}
					}
				}
				if old, ok := byKey[ref.key()]; ok {
					if ref.club == "" {
						ref.club = old.club
					}
					if ref.memo == "" {
						ref.memo = old.memo
					}
				}
				byKey[ref.key()] = ref
			}
		}
	}
	friends = make([]friendRef, 0, len(byKey))
	for _, f := range byKey {
		friends = append(friends, f)
	}
	sort.SliceStable(friends, func(i, j int) bool { return friends[i].key() < friends[j].key() })
	entries := make([]protocol.FriendInfoEntry, 0, len(friends))
	for _, f := range friends {
		entries = append(entries, friendInfoEntriesFor(f)...)
	}
	body := protocol.AccountFriendInfo(entries)
	projection := make([]map[string]any, 0, len(friends))
	for _, f := range friends {
		projection = append(projection, map[string]any{"account": f.account, "char": f.char, "club": f.club, "memo": f.memo})
	}
	log.Printf("friend_list_projection character_id=%d stored_or_merged=%d rendered_entries=%d payload_bytes=%d friends=%v", w.role.ID, len(friends), len(entries), len(body), projection)
	return body
}

// friendOnlineLists 返回与 friendList() 配套的「含在线状态」1364 列表体，每个在线好友
// 各一条（官服每次只带 1 个好友，不臆造多条目布局）。离线好友不产出。
func (w *worldSession) friendOnlineLists() [][]byte {
	if w.validateSocialOwner() != nil {
		return nil
	}
	self := friendRef{account: w.peer.accountName, char: w.role.Name, club: w.peer.adventureName}
	friends := onlineFriends.list(self.key())
	if len(friends) == 0 {
		return nil
	}
	out := make([][]byte, 0, len(friends))
	for _, f := range friends {
		if !friendOnline(f) {
			continue
		}
		if b := protocol.AccountFriendInfoOnlineWithMemo(f.char, f.displayName(), f.memo, uint16(w.role.ID)); len(b) > 0 {
			out = append(out, b)
		}
	}
	return out
}

// friendDiagnostics 返回「本机好友列表 + 各自在线判定」的只读快照（不改动任何下发行为）。
func (w *worldSession) friendDiagnostics() []map[string]any {
	if w == nil || w.peer == nil {
		return nil
	}
	self := friendRef{account: w.peer.accountName, char: w.role.Name, club: w.peer.adventureName}
	friends := onlineFriends.list(self.key())
	out := make([]map[string]any, 0, len(friends))
	for _, f := range friends {
		out = append(out, map[string]any{
			"club": f.club, "char": f.char, "account": f.account, "online": friendOnline(f),
		})
	}
	return out
}
