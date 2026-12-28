package database

import (
	"context"
	"encoding/json"
	"errors"
	"sync"
	"testing"
	"time"

	"dfolan/internal/crystal"
)

// 周限：同周期内原子占用到上限后必须拒绝，且失败事务不留下已购额度。
func TestAccountShopLimitWeeklyAtomic(t *testing.T) {
	s, ctx, role := shopGrantFixture(t)
	key := crystal.WeekKey(time.Now())

	if _, hit, err := claimInEvent(t, s, ctx, role, "buy-2", 2, 2, ShopLimitPeriodWeekly, key); err != nil || !hit {
		t.Fatalf("first claim: hit=%v err=%v", hit, err)
	}
	if bought, err := s.AccountShopLimitBought(ctx, role.AccountID, 308, 10401299, ShopLimitPeriodWeekly, key); err != nil || bought != 2 {
		t.Fatalf("after first claim: bought=%d err=%v", bought, err)
	}
	// 再买 1 件：条件 UPDATE 的 bought+1<=2 不成立，RowsAffected==0。
	if _, hit, err := claimInEvent(t, s, ctx, role, "buy-3", 1, 2, ShopLimitPeriodWeekly, key); err != nil || hit {
		t.Fatalf("second claim should miss: hit=%v err=%v", hit, err)
	}
	// 同一事务里先占额度再主动报错：整笔回滚，额度不增长。
	fail := errors.New("fixture rollback")
	_, _, err := s.CommitCharacterEventTx(ctx, role.AccountID, role.ID, role.ConfigVersion, "buy-fail", "shop-limit-v1",
		func(tx *Tx, current Character) (json.RawMessage, json.RawMessage, error) {
			if _, _, e := tx.ClaimAccountShopLimit(ctx, 308, 10401299, ShopLimitPeriodWeekly, key, 1, 2); e != nil {
				return nil, nil, e
			}
			return nil, nil, fail
		})
	if !errors.Is(err, fail) {
		t.Fatalf("expected rollback error, got %v", err)
	}
	if bought, err := s.AccountShopLimitBought(ctx, role.AccountID, 308, 10401299, ShopLimitPeriodWeekly, key); err != nil || bought != 2 {
		t.Fatalf("rollback changed bought: %d err=%v", bought, err)
	}
}

// 周键切换后额度重新计算：crystal.WeekKey 是唯一周口径。
func TestAccountShopLimitWeekRollover(t *testing.T) {
	s, ctx, role := shopGrantFixture(t)
	thisWeek := crystal.WeekKey(time.Now())
	nextWeek := crystal.WeekKey(time.Now().AddDate(0, 0, 7))
	if _, hit, err := claimInEvent(t, s, ctx, role, "w1", 1, 1, ShopLimitPeriodWeekly, thisWeek); err != nil || !hit {
		t.Fatalf("this week: hit=%v err=%v", hit, err)
	}
	if _, hit, err := claimInEvent(t, s, ctx, role, "w2", 1, 1, ShopLimitPeriodWeekly, thisWeek); err != nil || hit {
		t.Fatalf("this week again should miss: hit=%v err=%v", hit, err)
	}
	if _, hit, err := claimInEvent(t, s, ctx, role, "w3", 1, 1, ShopLimitPeriodWeekly, nextWeek); err != nil || !hit {
		t.Fatalf("next week should hit: hit=%v err=%v", hit, err)
	}
}

// 永久档：固定键 all，换周/换月都不重置。
func TestAccountShopLimitPermanent(t *testing.T) {
	s, ctx, role := shopGrantFixture(t)
	if _, hit, err := claimInEvent(t, s, ctx, role, "p1", 1, 1, ShopLimitPeriodPermanent, ShopLimitPermanentKey); err != nil || !hit {
		t.Fatalf("permanent first: hit=%v err=%v", hit, err)
	}
	if _, hit, err := claimInEvent(t, s, ctx, role, "p2", 1, 1, ShopLimitPeriodPermanent, ShopLimitPermanentKey); err != nil || hit {
		t.Fatalf("permanent second should miss: hit=%v err=%v", hit, err)
	}
}

// 并发两笔购买只能命中一次：条件更新必须由数据库串行化。
func TestAccountShopLimitConcurrentOnlyOneWins(t *testing.T) {
	s, ctx, role := shopGrantFixture(t)
	key := crystal.MonthKey(time.Now())
	var wg sync.WaitGroup
	var mu sync.Mutex
	hits := 0
	for _, eventKey := range []string{"c-a", "c-b"} {
		wg.Add(1)
		go func(eventKey string) {
			defer wg.Done()
			_, hit, err := claimInEvent(t, s, ctx, role, eventKey, 1, 1, ShopLimitPeriodMonthly, key)
			if err != nil {
				t.Errorf("%s: %v", eventKey, err)
				return
			}
			if hit {
				mu.Lock()
				hits++
				mu.Unlock()
			}
		}(eventKey)
	}
	wg.Wait()
	if hits != 1 {
		t.Fatalf("expected exactly one claim, got %d", hits)
	}
}

func claimInEvent(t *testing.T, s *Store, ctx context.Context, role Character, eventKey string,
	count, limit uint32, periodType int, periodKey string) (uint32, bool, error) {
	t.Helper()
	var bought uint32
	var hit bool
	_, _, err := s.CommitCharacterEventTx(ctx, role.AccountID, role.ID, role.ConfigVersion, eventKey, "shop-limit-v1",
		func(tx *Tx, current Character) (json.RawMessage, json.RawMessage, error) {
			var e error
			bought, hit, e = tx.ClaimAccountShopLimit(ctx, 308, 10401299, periodType, periodKey, count, limit)
			if e != nil {
				return nil, nil, e
			}
			return current.State, json.RawMessage(`{"ok":true}`), nil
		})
	return bought, hit, err
}
