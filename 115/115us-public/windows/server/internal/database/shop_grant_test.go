package database

import (
	"context"
	"encoding/json"
	"errors"
	"strings"
	"sync"
	"testing"
)

const shopGrantTemplate uint32 = 10327352

func shopGrantFixture(t *testing.T) (*Store, context.Context, Character) {
	t.Helper()
	s, ctx := sqlcTestStore(t)
	account, err := s.DevelopmentAccount(ctx, "shop-grant")
	if err != nil {
		t.Fatal(err)
	}
	role, err := s.CreateCharacter(ctx, Character{
		AccountID:     account,
		Name:          "Grant",
		ConfigVersion: strings.Repeat("a", 64),
		Request:       []byte{0},
		State:         json.RawMessage(`{"unknown":"keep"}`),
	}, 24)
	if err != nil {
		t.Fatal(err)
	}
	return s, ctx, role
}

func commitGrantEvent(t *testing.T, s *Store, ctx context.Context, role Character, key string,
	apply func(*Tx, Character) error) (bool, error) {
	t.Helper()
	_, applied, err := s.CommitCharacterEventTx(ctx, role.AccountID, role.ID, role.ConfigVersion, key, "shop-grant-v1",
		func(tx *Tx, current Character) (json.RawMessage, json.RawMessage, error) {
			if e := apply(tx, current); e != nil {
				return nil, nil, e
			}
			return current.State, json.RawMessage(`{"ok":true}`), nil
		})
	return applied, err
}

// 买 1 件登记 1，买 3 件一次登记 3；开箱按 remaining>0 每次 -1，扣到 0 后不再命中。
func TestShopGrantAddAndAtomicTake(t *testing.T) {
	s, ctx, role := shopGrantFixture(t)
	if applied, err := commitGrantEvent(t, s, ctx, role, "buy-1", func(tx *Tx, _ Character) error {
		return tx.AddShopGrant(ctx, shopGrantTemplate, 1)
	}); err != nil || !applied {
		t.Fatalf("buy 1: %v %v", applied, err)
	}
	if remaining, err := s.ShopGrantRemaining(ctx, role.ID, shopGrantTemplate); err != nil || remaining != 1 {
		t.Fatalf("after buy 1: remaining=%d err=%v", remaining, err)
	}
	if applied, err := commitGrantEvent(t, s, ctx, role, "buy-3", func(tx *Tx, _ Character) error {
		return tx.AddShopGrant(ctx, shopGrantTemplate, 3)
	}); err != nil || !applied {
		t.Fatalf("buy 3: %v %v", applied, err)
	}
	if remaining, err := s.ShopGrantRemaining(ctx, role.ID, shopGrantTemplate); err != nil || remaining != 4 {
		t.Fatalf("after buy 3: remaining=%d err=%v", remaining, err)
	}
	hits := 0
	if applied, err := commitGrantEvent(t, s, ctx, role, "open-5", func(tx *Tx, _ Character) error {
		for i := 0; i < 5; i++ {
			taken, err := tx.TakeShopGrant(ctx, shopGrantTemplate)
			if err != nil {
				return err
			}
			if taken {
				hits++
			}
		}
		return nil
	}); err != nil || !applied {
		t.Fatalf("open 5: %v %v", applied, err)
	}
	if hits != 4 {
		t.Fatalf("expected 4 atomic takes, got %d", hits)
	}
	if remaining, err := s.ShopGrantRemaining(ctx, role.ID, shopGrantTemplate); err != nil || remaining != 0 {
		t.Fatalf("after takes: remaining=%d err=%v", remaining, err)
	}
}

// 购买事务失败时台账必须一起回滚：不能出现「没买到货却留下额度」。
func TestShopGrantRollbackLeavesNoGrant(t *testing.T) {
	s, ctx, role := shopGrantFixture(t)
	fail := errors.New("fixture apply failed")
	if applied, err := commitGrantEvent(t, s, ctx, role, "buy-fail", func(tx *Tx, _ Character) error {
		if e := tx.AddShopGrant(ctx, shopGrantTemplate, 3); e != nil {
			return e
		}
		return fail
	}); applied || !errors.Is(err, fail) {
		t.Fatalf("expected rollback, applied=%v err=%v", applied, err)
	}
	if remaining, err := s.ShopGrantRemaining(ctx, role.ID, shopGrantTemplate); err != nil || remaining != 0 {
		t.Fatalf("rollback left grant: remaining=%d err=%v", remaining, err)
	}
}

// 并发两笔开箱只有一笔拿到额度：条件更新必须有 RowsAffected==1 的判定。
func TestShopGrantConcurrentTakeOnlyOneWins(t *testing.T) {
	s, ctx, role := shopGrantFixture(t)
	if applied, err := commitGrantEvent(t, s, ctx, role, "seed", func(tx *Tx, _ Character) error {
		return tx.AddShopGrant(ctx, shopGrantTemplate, 1)
	}); err != nil || !applied {
		t.Fatalf("seed: %v %v", applied, err)
	}
	var wg sync.WaitGroup
	var mu sync.Mutex
	hits := 0
	for _, key := range []string{"open-a", "open-b"} {
		wg.Add(1)
		go func(key string) {
			defer wg.Done()
			var taken bool
			_, err := commitGrantEvent(t, s, ctx, role, key, func(tx *Tx, _ Character) error {
				var e error
				taken, e = tx.TakeShopGrant(ctx, shopGrantTemplate)
				return e
			})
			if err != nil {
				t.Errorf("%s: %v", key, err)
				return
			}
			if taken {
				mu.Lock()
				hits++
				mu.Unlock()
			}
		}(key)
	}
	wg.Wait()
	if hits != 1 {
		t.Fatalf("expected exactly one take, got %d", hits)
	}
	if remaining, err := s.ShopGrantRemaining(ctx, role.ID, shopGrantTemplate); err != nil || remaining != 0 {
		t.Fatalf("remaining=%d err=%v", remaining, err)
	}
}
