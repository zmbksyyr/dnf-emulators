package crystal_test

import (
	"context"
	"errors"
	"path/filepath"
	"testing"

	"dfolan/internal/crystal"
	"dfolan/internal/database"
)

func TestGrantSpendBalanceAreAtomic(t *testing.T) {
	ctx := context.Background()
	store, err := database.Open(ctx, database.Config{SQLitePath: filepath.Join(t.TempDir(), "crystal.db"), MaxConnections: 2})
	if err != nil {
		t.Fatalf("open: %v", err)
	}
	defer store.Close()
	account, err := store.DevelopmentAccount(ctx, "crystal-service")
	if err != nil {
		t.Fatal(err)
	}
	service, err := crystal.New(store, 1000)
	if err != nil {
		t.Fatal(err)
	}

	// 400 入账，无溢出。
	result, err := service.Grant(ctx, account, 3033, 400)
	if err != nil || result.Stored != 400 || result.Overflow != 0 || result.Balance != 400 {
		t.Fatalf("grant 400 = %+v, %v", result, err)
	}
	// 再入 700：只装得下 600，剩余 100 以溢出返回，不截断、不拆分、不丢弃。
	result, err = service.Grant(ctx, account, 3033, 700)
	if err != nil || result.Stored != 600 || result.Overflow != 100 || result.Balance != 1000 {
		t.Fatalf("grant overflow = %+v, %v", result, err)
	}
	// 已满：全部算溢出，余额不变。
	result, err = service.Grant(ctx, account, 3033, 5)
	if err != nil || result.Stored != 0 || result.Overflow != 5 || result.Balance != 1000 {
		t.Fatalf("grant while full = %+v, %v", result, err)
	}
	// 扣减成功。
	result, err = service.Spend(ctx, account, 3033, 300)
	if err != nil || result.Stored != 300 || result.Balance != 700 {
		t.Fatalf("spend 300 = %+v, %v", result, err)
	}
	// 余额不足：整笔拒绝，不做部分扣减。
	if _, err = service.Spend(ctx, account, 3033, 800); !errors.Is(err, crystal.ErrInsufficient) {
		t.Fatalf("insufficient spend err = %v, want ErrInsufficient", err)
	}
	balances, err := service.Balance(ctx, account)
	if err != nil {
		t.Fatal(err)
	}
	if balances[3033] != 700 {
		t.Fatalf("balance after rejected spend = %d, want 700", balances[3033])
	}
	// 3037（无色）不属于四色晶体槽位。
	if _, err = service.Grant(ctx, account, 3037, 1); !errors.Is(err, crystal.ErrInvalidTemplate) {
		t.Fatalf("3037 err = %v, want ErrInvalidTemplate", err)
	}
}
