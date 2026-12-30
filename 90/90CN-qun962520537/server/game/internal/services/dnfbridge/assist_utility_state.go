package dnfbridge

// 内辅 v1.0.0.9 的进程内状态：`--req` 幂等缓存 + 预览快照（一次性，120 秒）。
//
//   - 幂等缓存：同一 (角色, 命令, req) 在 10 分钟内重复请求直接返回**第一次**的回执，
//     不重复执行（拾取/出售/分解都是资产事务，重复执行=重复扣发）；
//   - 预览快照：`preview` 生成的 snap 只在 120 秒内、且**只能用一次**有效，`commit`
//     取出即删（无论提交成功与否，都要重新预览）——这是"先看后做"的防误触边界。
//
// 同一个 req 的并发请求由每个 key 一把互斥锁串行化，避免两条并发请求都穿透缓存。

import (
	"crypto/sha1"
	"encoding/hex"
	"fmt"
	"sort"
	"strings"
	"sync"
	"time"
)

const (
	// assistReqCacheTTL 是 --req 幂等窗口（规格 §2：「10 分钟内重复请求返回同一份结果」）。
	assistReqCacheTTL = 10 * time.Minute
	// assistReqLenMin/assistReqLenMax 是 --req 的长度约束（规格 §2：8~32 位）。
	assistReqLenMin = 8
	assistReqLenMax = 32
	// assistPlanTTL 是 preview 快照的有效期（规格 §3：120 秒）。
	assistPlanTTL = 120 * time.Second
)

// assistValidRequestID 校验客户端生成的 --req：8~32 位 [A-Za-z0-9_-]。
func assistValidRequestID(req string) bool {
	if len(req) < assistReqLenMin || len(req) > assistReqLenMax {
		return false
	}
	for _, r := range req {
		switch {
		case r >= 'a' && r <= 'z', r >= 'A' && r <= 'Z', r >= '0' && r <= '9', r == '_', r == '-':
		default:
			return false
		}
	}
	return true
}

// assistRequestKey 是幂等缓存的键：角色 + 命令 + req（不同角色/命令互不串味）。
func assistRequestKey(characterID uint16, command, req string) string {
	return fmt.Sprintf("%d|%s|%s", characterID, command, req)
}

type assistReplyCacheEntry struct {
	Reply   string
	Expires time.Time
}

// assistReplyCache 是 --req 的幂等回执缓存。
type assistReplyCache struct {
	mu      sync.Mutex
	now     func() time.Time
	entries map[string]assistReplyCacheEntry
	locks   map[string]*sync.Mutex
}

func newAssistReplyCache() *assistReplyCache {
	return &assistReplyCache{
		now:     time.Now,
		entries: make(map[string]assistReplyCacheEntry),
		locks:   make(map[string]*sync.Mutex),
	}
}

var assistReplies = newAssistReplyCache()

// do 执行（或复用）一次幂等请求：
//   - 命中未过期缓存 → 直接返回第一次的回执，fn 不执行；
//   - 未命中 → 在 key 级互斥锁内再查一次（防并发穿透），执行 fn；
//   - fn 返回 cacheable=true 才写缓存（失败结果可重试，不进缓存）。
func (c *assistReplyCache) do(key string, fn func() (reply string, cacheable bool)) string {
	lock := c.keyLock(key)
	lock.Lock()
	defer lock.Unlock()
	now := c.now()
	c.mu.Lock()
	if entry, ok := c.entries[key]; ok && now.Before(entry.Expires) {
		c.mu.Unlock()
		return entry.Reply
	}
	for existing, entry := range c.entries {
		if !now.Before(entry.Expires) {
			delete(c.entries, existing)
		}
	}
	c.mu.Unlock()
	reply, cacheable := fn()
	if cacheable {
		c.mu.Lock()
		c.entries[key] = assistReplyCacheEntry{Reply: reply, Expires: now.Add(assistReqCacheTTL)}
		c.mu.Unlock()
	}
	return reply
}

// keyLock 返回某个 key 专属的互斥锁（懒创建；配合 entries 清理不会无限增长）。
func (c *assistReplyCache) keyLock(key string) *sync.Mutex {
	c.mu.Lock()
	defer c.mu.Unlock()
	lock, ok := c.locks[key]
	if !ok {
		lock = &sync.Mutex{}
		c.locks[key] = lock
	}
	return lock
}

// assistPlanKind 区分快照来源（sell / disjoint），防止把出售快照拿去提交分解。
type assistPlanKind string

const (
	assistPlanKindSell     assistPlanKind = "sell"
	assistPlanKindDisjoint assistPlanKind = "disjoint"
)

// assistSellEntry 是一条出售候选（快照里保存的就是它，commit 时逐条复核）。
type assistSellEntry struct {
	Slot   int16
	ItemID uint32
	Count  int64
	Rarity int64
	Price  int64
	Name   string
}

// assistSavedPlan 是 preview 存下来的"待确认计划"。
type assistSavedPlan struct {
	Kind        assistPlanKind
	CharacterID uint16
	Count       int
	Gold        int64
	Sell        []assistSellEntry
	Slots       []int16
	ByRarity    map[int64]int
	Expires     time.Time
}

// assistPlanStore 是 120 秒、一次性的预览快照账本。
type assistPlanStore struct {
	mu    sync.Mutex
	now   func() time.Time
	plans map[string]assistSavedPlan
}

func newAssistPlanStore() *assistPlanStore {
	return &assistPlanStore{now: time.Now, plans: make(map[string]assistSavedPlan)}
}

var assistPlans = newAssistPlanStore()

// save 保存一份预览快照（同 snap 覆盖，正常不会撞：snap 是内容哈希）。
func (p *assistPlanStore) save(snap string, plan assistSavedPlan) {
	now := p.now().UTC()
	plan.Expires = now.Add(assistPlanTTL)
	p.mu.Lock()
	defer p.mu.Unlock()
	for existing, saved := range p.plans {
		if !now.Before(saved.Expires) {
			delete(p.plans, existing)
		}
	}
	p.plans[snap] = plan
}

// claim 取出并**删除**一份快照（一次性）。kind/角色不匹配时不动它并返回 false，
// 避免有人拿别人的 snap 把自己的预览烧掉。
func (p *assistPlanStore) claim(snap string, kind assistPlanKind, characterID uint16) (assistSavedPlan, bool) {
	now := p.now().UTC()
	p.mu.Lock()
	defer p.mu.Unlock()
	saved, ok := p.plans[snap]
	if !ok {
		return assistSavedPlan{}, false
	}
	if !now.Before(saved.Expires) {
		delete(p.plans, snap)
		return assistSavedPlan{}, false
	}
	if saved.Kind != kind || saved.CharacterID != characterID {
		return assistSavedPlan{}, false
	}
	delete(p.plans, snap)
	return saved, true
}

// assistPlanCount 报告当前未过期的快照数量（只供单测断言"一次性"语义）。
func (p *assistPlanStore) count() int {
	now := p.now().UTC()
	p.mu.Lock()
	defer p.mu.Unlock()
	alive := 0
	for _, saved := range p.plans {
		if now.Before(saved.Expires) {
			alive++
		}
	}
	return alive
}

// assistSellSnapID 计算出售预览的 snap：
// sha1(charId | 排序后的 slot:id:count 列表 | count | gold)（规格 §3）。
func assistSellSnapID(characterID uint16, entries []assistSellEntry, count int, gold int64) string {
	parts := make([]string, 0, len(entries))
	for _, entry := range entries {
		parts = append(parts, fmt.Sprintf("%d:%d:%d", entry.Slot, entry.ItemID, entry.Count))
	}
	sort.Strings(parts)
	sum := sha1.Sum([]byte(fmt.Sprintf("%d|%s|%d|%d", characterID, strings.Join(parts, ","), count, gold)))
	return hex.EncodeToString(sum[:])
}

// assistDisjointSnapID 计算分解预览的 snap：同样的口径（角色 + 排序槽位 + 件数）。
func assistDisjointSnapID(characterID uint16, slots []int16, count int) string {
	ordered := make([]int, 0, len(slots))
	for _, slot := range slots {
		ordered = append(ordered, int(slot))
	}
	sort.Ints(ordered)
	parts := make([]string, 0, len(ordered))
	for _, slot := range ordered {
		parts = append(parts, fmt.Sprintf("%d", slot))
	}
	sum := sha1.Sum([]byte(fmt.Sprintf("%d|disjoint|%s|%d", characterID, strings.Join(parts, ","), count)))
	return hex.EncodeToString(sum[:])
}

// resetAssistUtilityStateForTest 清空幂等缓存与预览快照（只供单测，避免用例互相污染）。
func resetAssistUtilityStateForTest() {
	assistReplies = newAssistReplyCache()
	assistPlans = newAssistPlanStore()
}
