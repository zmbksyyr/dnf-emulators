// [115US-NEW:online-count] 二开新增（上游基线无此文件）
package main

import (
	"sort"
	"strings"
	"sync"
)

// onlineDirectory 是本进程内所有在线游戏连接的全局目录，供「转达/投递」在
// 本 hub 之外查找目标。
//
// 背景：一个 lanHub 只登记它自己 publish 的连接。当一个进程里出现多个 hub
// （例如按监听端口/频道各自成 hub）时，同场景与本 hub 全量两条路径都看不到
// 另一个 hub 的玩家，加好友/交易转达就会以「hub 里也没有」收场。本目录不改变
// hub 的可见性语义，只作为**最后一级**回退：连接进入世界时注册、离开（断线、
// 切角色、回角色列表）时注销；键包含角色名与 actor，并记录所属频道与 hub。
//
// 投递不在这里写 socket：目录只保存连接自己的 lanPeer，落点仍走 peer.send
// （与 lanHub.flush 完全相同的线程安全用法），因此不存在跨 goroutine 直接写
// 连接造成的竞态。目录自身的读写由 mu 保护，可被任意连接 goroutine 并发调用。
type onlineDirectory struct {
	mu              sync.RWMutex
	entries         map[*lanPeer]*onlineEntry
	byName          map[string]map[*lanPeer]struct{}
	byAccountName   map[string]map[*lanPeer]struct{}
	byAdventureName map[string]map[*lanPeer]struct{}
	byActor         map[uint16]map[*lanPeer]struct{}
}

// onlineEntry 是注册时的一次快照。角色名、账号名、冒险团名与 actor 在入场后不再改写，
// 快照出来后即使 lanPeer 的字段被本 hub 锁保护地改写，目录查找也不必再读那些字段。
type onlineEntry struct {
	peer        *lanPeer
	hub         *lanHub
	channel     uint32
	name        string
	accountName string
	// adventureName 是该账号的冒险团名（账号代表名，加好友名字块的权威取值）。
	adventureName string
	actor         uint16
}

func newOnlineDirectory() *onlineDirectory {
	return &onlineDirectory{
		entries:         map[*lanPeer]*onlineEntry{},
		byName:          map[string]map[*lanPeer]struct{}{},
		byAccountName:   map[string]map[*lanPeer]struct{}{},
		byAdventureName: map[string]map[*lanPeer]struct{}{},
		byActor:         map[uint16]map[*lanPeer]struct{}{},
	}
}

// onlinePeers 是进程级单例目录。
var onlinePeers = newOnlineDirectory()

// register 登记一个已发布的连接。重复登记同一 lanPeer 先清掉旧索引，保证幂等。
func (d *onlineDirectory) register(p *lanPeer, hub *lanHub, channel uint32) {
	if d == nil || p == nil {
		return
	}
	d.mu.Lock()
	defer d.mu.Unlock()
	d.removeLocked(p)
	e := &onlineEntry{peer: p, hub: hub, channel: channel, name: p.name, accountName: p.accountName, adventureName: p.adventureName, actor: p.actorID}
	d.entries[p] = e
	if e.name != "" {
		d.addIndexLocked(d.byName, e.name, p)
	}
	if e.accountName != "" {
		d.addIndexLocked(d.byAccountName, e.accountName, p)
	}
	// 冒险团名索引：加好友名字块（块0 = 对方冒险团名）首先要命中它；账号名索引保留为
	// 兜底，避免此前"靠账号名匹配成功"的路径回退。
	if e.adventureName != "" {
		d.addIndexLocked(d.byAdventureName, e.adventureName, p)
	}
	if e.actor != 0 {
		d.addActorIndexLocked(e.actor, p)
	}
}

// unregister 注销一个连接；重复注销安全。
func (d *onlineDirectory) unregister(p *lanPeer) {
	if d == nil || p == nil {
		return
	}
	d.mu.Lock()
	defer d.mu.Unlock()
	d.removeLocked(p)
}

func (d *onlineDirectory) removeLocked(p *lanPeer) {
	e, ok := d.entries[p]
	if !ok {
		return
	}
	delete(d.entries, p)
	if e.name != "" {
		if set := d.byName[e.name]; set != nil {
			delete(set, p)
			if len(set) == 0 {
				delete(d.byName, e.name)
			}
		}
	}
	if e.accountName != "" {
		if set := d.byAccountName[e.accountName]; set != nil {
			delete(set, p)
			if len(set) == 0 {
				delete(d.byAccountName, e.accountName)
			}
		}
	}
	if e.adventureName != "" {
		if set := d.byAdventureName[e.adventureName]; set != nil {
			delete(set, p)
			if len(set) == 0 {
				delete(d.byAdventureName, e.adventureName)
			}
		}
	}
	if e.actor != 0 {
		if set := d.byActor[e.actor]; set != nil {
			delete(set, p)
			if len(set) == 0 {
				delete(d.byActor, e.actor)
			}
		}
	}
}

func (d *onlineDirectory) addIndexLocked(index map[string]map[*lanPeer]struct{}, key string, p *lanPeer) {
	set := index[key]
	if set == nil {
		set = map[*lanPeer]struct{}{}
		index[key] = set
	}
	set[p] = struct{}{}
}

func (d *onlineDirectory) addActorIndexLocked(actor uint16, p *lanPeer) {
	set := d.byActor[actor]
	if set == nil {
		set = map[*lanPeer]struct{}{}
		d.byActor[actor] = set
	}
	set[p] = struct{}{}
}

// lookupByName 返回目录中角色名等于 name、且不是 self 的连接快照。重名时按
// (channel, actor, roleID) 排序，保证结果稳定（先投较小编号频道上的那个）。
func (d *onlineDirectory) lookupByName(name string, self *lanPeer) []onlineEntry {
	return d.lookupIndexed(d.byName, name, self)
}

// lookupByAccountName 返回目录中账号名（登录名）等于 name、且不是 self 的连接快照。
// 加好友请求体里带的是账号级名字，故这是与角色名并列的匹配维度；账号名索引是**兜底**
// （权威维度是冒险团名，见 lookupByAdventureName）。排序规则同 lookupByName。
func (d *onlineDirectory) lookupByAccountName(name string, self *lanPeer) []onlineEntry {
	return d.lookupIndexed(d.byAccountName, name, self)
}

// lookupByAdventureName 返回目录中冒险团名（账号代表名）等于 name、且不是 self 的连接
// 快照。加好友名字块（块0）的权威取值就是冒险团名，故这是首选匹配维度。排序同上。
func (d *onlineDirectory) lookupByAdventureName(name string, self *lanPeer) []onlineEntry {
	return d.lookupIndexed(d.byAdventureName, name, self)
}

// isOnline 报告目录里是否存在角色名等于 char、冒险团名等于 adventure 或账号名等于
// account 的在线连接。用于好友列表下发时判定好友是否在线。**这是进程内存态**：只反映本
// 进程当前登记的连接（进入世界时注册、离开时注销），进程重启即丢，不查库、不跨进程。
func (d *onlineDirectory) isOnline(account, adventure, char string) bool {
	if d == nil {
		return false
	}
	d.mu.RLock()
	defer d.mu.RUnlock()
	if char != "" && len(d.byName[char]) > 0 {
		return true
	}
	if adventure != "" && len(d.byAdventureName[adventure]) > 0 {
		return true
	}
	if account != "" && len(d.byAccountName[account]) > 0 {
		return true
	}
	return false
}

// lookupIndexed 从某个字符串索引里取键相等的连接快照，排除 self，稳定排序。
func (d *onlineDirectory) lookupIndexed(index map[string]map[*lanPeer]struct{}, key string, self *lanPeer) []onlineEntry {
	if d == nil || key == "" {
		return nil
	}
	d.mu.RLock()
	defer d.mu.RUnlock()
	var out []onlineEntry
	for p := range index[key] {
		if p == self {
			continue
		}
		e := d.entries[p]
		if e == nil || e.peer.send == nil {
			continue
		}
		out = append(out, *e)
	}
	sortOnlineEntries(out)
	return out
}

// lookupCharNameFold 是 lookupByName 的大小写不敏感兜底：精确索引全不中时，
// 扫描全部条目按 EqualFold 匹配角色名。排序规则同上。
func (d *onlineDirectory) lookupCharNameFold(name string, self *lanPeer) []onlineEntry {
	return d.lookupFold(name, self, func(e *onlineEntry) string { return e.name })
}

// lookupAccountNameFold 是 lookupByAccountName 的大小写不敏感兜底。
func (d *onlineDirectory) lookupAccountNameFold(name string, self *lanPeer) []onlineEntry {
	return d.lookupFold(name, self, func(e *onlineEntry) string { return e.accountName })
}

// lookupAdventureNameFold 是 lookupByAdventureName 的大小写不敏感兜底。
func (d *onlineDirectory) lookupAdventureNameFold(name string, self *lanPeer) []onlineEntry {
	return d.lookupFold(name, self, func(e *onlineEntry) string { return e.adventureName })
}

func (d *onlineDirectory) lookupFold(name string, self *lanPeer, key func(*onlineEntry) string) []onlineEntry {
	if d == nil || name == "" {
		return nil
	}
	d.mu.RLock()
	defer d.mu.RUnlock()
	var out []onlineEntry
	for p, e := range d.entries {
		if p == self || e == nil || e.peer.send == nil {
			continue
		}
		if candidate := key(e); candidate != "" && strings.EqualFold(candidate, name) {
			out = append(out, *e)
		}
	}
	sortOnlineEntries(out)
	return out
}

// lookupByActor 返回目录中 actor 匹配、且不是 self 的连接快照，排序规则同上。
func (d *onlineDirectory) lookupByActor(actor uint16, self *lanPeer) []onlineEntry {
	if d == nil || actor == 0 {
		return nil
	}
	d.mu.RLock()
	defer d.mu.RUnlock()
	var out []onlineEntry
	for p := range d.byActor[actor] {
		if p == self {
			continue
		}
		e := d.entries[p]
		if e == nil || e.peer.send == nil {
			continue
		}
		out = append(out, *e)
	}
	sortOnlineEntries(out)
	return out
}

// findGlobalPeerByActor 在进程级全局在线目录里按 actor 找目标，返回
// (命中连接, 目标频道)；找不到返回 (nil, 0)。
func findGlobalPeerByActor(actor uint16, self *lanPeer) (*lanPeer, uint32) {
	entries := onlinePeers.lookupByActor(actor, self)
	if len(entries) == 0 {
		return nil, 0
	}
	return entries[0].peer, entries[0].channel
}

func sortOnlineEntries(out []onlineEntry) {
	sort.Slice(out, func(i, j int) bool {
		if out[i].channel != out[j].channel {
			return out[i].channel < out[j].channel
		}
		if out[i].actor != out[j].actor {
			return out[i].actor < out[j].actor
		}
		return out[i].peer.roleID < out[j].peer.roleID
	})
}

// maxOnlineDiagnostics 是转达诊断事件里 online 字段最多写入的条目数；超出的部分不写，
// 仅置 online_truncated=true，避免在线人数多时日志体积失控。
const maxOnlineDiagnostics = 32

// snapshot 返回当前在线条目的只读摘要，仅用于诊断日志。每项含角色名（char_name）、
// 账号名（account_name）、actor 与所属频道（channel）。lanHub 当前没有可用标识，故不含
// hub 字段。返回的 map 与其中的字符串值都是新对象/值拷贝，不引用目录内部状态；持读锁
// 期间完成拷贝，可与其他 goroutine 的 register/unregister 并发调用。
func (d *onlineDirectory) snapshot() []map[string]any {
	if d == nil {
		return nil
	}
	d.mu.RLock()
	entries := make([]onlineEntry, 0, len(d.entries))
	for _, e := range d.entries {
		if e == nil {
			continue
		}
		entries = append(entries, *e)
	}
	d.mu.RUnlock()
	sortOnlineEntries(entries)
	out := make([]map[string]any, 0, len(entries))
	for i := range entries {
		e := &entries[i]
		out = append(out, map[string]any{
			"char_name":      e.name,
			"account_name":   e.accountName,
			"adventure_name": e.adventureName,
			"actor":          e.actor,
			"channel":        e.channel,
		})
	}
	return out
}

// count 返回当前在线条目数（只读），供成功分支的 online_count 对比字段使用。
func (d *onlineDirectory) count() int {
	if d == nil {
		return 0
	}
	d.mu.RLock()
	defer d.mu.RUnlock()
	return len(d.entries)
}

// onlineSnapshot 组装诊断事件的在线字段：items 为前 maxOnlineDiagnostics 条摘要，
// count 为条目总数；条目多于上限时 truncated=true（只保留前 maxOnlineDiagnostics 条）。
func onlineSnapshot() (items []map[string]any, count int, truncated bool) {
	all := onlinePeers.snapshot()
	count = len(all)
	if count > maxOnlineDiagnostics {
		return all[:maxOnlineDiagnostics], count, true
	}
	return all, count, false
}
