package crystal_test

import (
	"testing"
	"time"

	"dfolan/internal/catalog"
	"dfolan/internal/crystal"
)

func TestShouldPromptThrottlesSameAccountAndWater(t *testing.T) {
	now := time.Date(2026, 11, 9, 12, 0, 0, 0, time.UTC)
	last := map[crystal.PromptKey]time.Time{}
	key := crystal.PromptKey{Account: 7, Water: 900}
	if !crystal.ShouldPrompt(now, last, key, 10*time.Second) {
		t.Fatal("first prompt must be allowed")
	}
	last[key] = now
	if crystal.ShouldPrompt(now.Add(9*time.Second), last, key, 10*time.Second) {
		t.Fatal("same account/water inside 10s must be suppressed")
	}
	if !crystal.ShouldPrompt(now.Add(10*time.Second), last, key, 10*time.Second) {
		t.Fatal("same account/water after 10s must be allowed")
	}
	otherWater := crystal.PromptKey{Account: 7, Water: 901}
	if !crystal.ShouldPrompt(now.Add(time.Second), last, otherWater, 10*time.Second) {
		t.Fatal("a different water level must not be throttled by 900")
	}
	otherAccount := crystal.PromptKey{Account: 8, Water: 900}
	if !crystal.ShouldPrompt(now.Add(time.Second), last, otherAccount, 10*time.Second) {
		t.Fatal("a different account must not be throttled by account 7")
	}
}

// 读取配置的 high_water（0.9×cap=900）与 prompt_throttle_seconds（10s）。
func TestShouldPromptForEconomyReadsConfig(t *testing.T) {
	economy, err := catalog.LoadActivityEconomy("../../configs/activity-economy.json")
	if err != nil {
		t.Fatalf("load activity economy: %v", err)
	}
	if economy.HighWater() != 900 || economy.PromptThrottle() != 10*time.Second {
		t.Fatalf("economy prompt policy = water %d throttle %s", economy.HighWater(), economy.PromptThrottle())
	}
	now := time.Date(2026, 11, 9, 12, 0, 0, 0, time.UTC)
	last := map[crystal.PromptKey]time.Time{}
	allowed, err := crystal.ShouldPromptForEconomy(now, last, 3, economy)
	if err != nil || !allowed {
		t.Fatalf("first economy prompt = %v, %v", allowed, err)
	}
	last[crystal.PromptKey{Account: 3, Water: economy.HighWater()}] = now
	allowed, err = crystal.ShouldPromptForEconomy(now.Add(5*time.Second), last, 3, economy)
	if err != nil || allowed {
		t.Fatalf("throttled economy prompt = %v, %v", allowed, err)
	}
}
