package crystal

import (
	"fmt"
	"sync"
	"time"

	"dfolan/internal/catalog"
)

// PromptKey 是同一条提示的去重键：同一账号 + 同一水位只节流一次。
type PromptKey struct {
	Account int64
	Water   uint32
}

// ShouldPrompt 是纯函数：距同一 key 上次提示不足 throttle 就不再提示。
// last 只读，调用方在真正提示后自行记录 now。
func ShouldPrompt(now time.Time, last map[PromptKey]time.Time, key PromptKey, throttle time.Duration) bool {
	if throttle <= 0 {
		return true
	}
	prev, ok := last[key]
	return !ok || now.Sub(prev) >= throttle
}

// ShouldPromptForEconomy 从活动经济配置读取 high_water（0.9×cap，已换算成绝对值）
// 与 prompt_throttle_seconds，再按 (账号, 水位) 做同一套节流判定。
func ShouldPromptForEconomy(now time.Time, last map[PromptKey]time.Time, account int64, economy *catalog.ActivityEconomy) (bool, error) {
	if economy == nil {
		return false, fmt.Errorf("activity economy unavailable")
	}
	key := PromptKey{Account: account, Water: economy.HighWater()}
	return ShouldPrompt(now, last, key, economy.PromptThrottle()), nil
}

// Prompter owns the throttle state for the "crystal full" prompt. The state is
// process-local memory: a 10-second window does not need durability, and a
// restart can only allow one extra prompt. No packet is emitted here; the
// uplink contract (CMD429) is still waiting on the packet capture.
type Prompter struct {
	mu      sync.Mutex
	last    map[PromptKey]time.Time
	economy *catalog.ActivityEconomy
	now     func() time.Time
}

// NewPrompter returns a prompter driven by the activity economy config. A nil
// economy disables prompting rather than guessing defaults.
func NewPrompter(economy *catalog.ActivityEconomy) *Prompter {
	return &Prompter{last: map[PromptKey]time.Time{}, economy: economy, now: time.Now}
}

// Allow reports whether the prompt may be shown now and records the decision
// time when it returns true.
func (p *Prompter) Allow(account int64) bool {
	if p == nil || p.economy == nil {
		return false
	}
	now := p.now()
	p.mu.Lock()
	defer p.mu.Unlock()
	ok, err := ShouldPromptForEconomy(now, p.last, account, p.economy)
	if err != nil || !ok {
		return false
	}
	p.last[PromptKey{Account: account, Water: p.economy.HighWater()}] = now
	return true
}
