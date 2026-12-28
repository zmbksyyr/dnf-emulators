package database

import (
	"encoding/json"
	"strings"
	"testing"
)

// 商城点券消费按 1/10 返还里程（反馈：购买弹窗写"里程奖励 100 积分"，扣 1000 点券
// 却一分不给）。入账必须和扣款同事务，重放不能再返一次。
func TestCashPurchaseAccruesMileage(t *testing.T) {
	s, ctx := sqlcTestStore(t)
	account, err := s.DevelopmentAccount(ctx, "mileage-accrual")
	if err != nil {
		t.Fatal(err)
	}
	role, err := s.CreateCharacter(ctx, Character{AccountID: account, Name: "Mileage", Request: []byte{0},
		ConfigVersion: strings.Repeat("a", 64), State: json.RawMessage(`{}`)}, 24)
	if err != nil {
		t.Fatal(err)
	}
	if _, err = s.ApplyGrant(ctx, Grant{ID: "mileage-fund", AccountID: account, Cera: 5000,
		Operator: "fixture", Reason: "mileage accrual test"}, nil); err != nil {
		t.Fatal(err)
	}
	order := func(key string, price uint32) CashOrder {
		return CashOrder{Key: key, Account: account, Character: role.ID, Source: role.ConfigVersion,
			Lines: []CashOrderLine{{Product: 1, Template: 2, Quantity: 1, Units: 1, UnitPrice: price}}}
	}

	receipt, applied, err := s.PurchaseCash(ctx, order("mileage-order-0001", 1000))
	if err != nil || !applied {
		t.Fatalf("purchase: applied=%v err=%v", applied, err)
	}
	if receipt.MileageEarned != 100 || receipt.MileageTotal != 100 || receipt.MileageGauge != 100 {
		t.Fatalf("receipt mileage = earned %d / total %d / gauge %d，期望 100/100/100",
			receipt.MileageEarned, receipt.MileageTotal, receipt.MileageGauge)
	}
	balance, gauge, err := s.AccountMileageState(ctx, account)
	if err != nil {
		t.Fatal(err)
	}
	if balance != 100 || gauge != 100 {
		t.Fatalf("stored mileage = %d/%d，期望 100/100", balance, gauge)
	}

	// 重放同一订单：不再返还，读库也不变。
	replay, applied, err := s.PurchaseCash(ctx, order("mileage-order-0001", 1000))
	if err != nil || applied {
		t.Fatalf("replay: applied=%v err=%v", applied, err)
	}
	if replay.MileageEarned != 100 || replay.MileageTotal != 100 {
		t.Fatalf("replay mileage = %d/%d，期望原始回执 100/100", replay.MileageEarned, replay.MileageTotal)
	}
	if balance, gauge, err = s.AccountMileageState(ctx, account); err != nil || balance != 100 || gauge != 100 {
		t.Fatalf("replay changed stored mileage: %d/%d err=%v", balance, gauge, err)
	}

	// 第二单叠加，且不足 10 点券的部分向下取整（25 → 2）。
	receipt, applied, err = s.PurchaseCash(ctx, order("mileage-order-0002", 25))
	if err != nil || !applied {
		t.Fatalf("second purchase: applied=%v err=%v", applied, err)
	}
	if receipt.MileageEarned != 2 || receipt.MileageTotal != 102 || receipt.MileageGauge != 102 {
		t.Fatalf("second receipt mileage = %d/%d/%d，期望 2/102/102",
			receipt.MileageEarned, receipt.MileageTotal, receipt.MileageGauge)
	}
	if balance, gauge, err = s.AccountMileageState(ctx, account); err != nil || balance != 102 || gauge != 102 {
		t.Fatalf("stored mileage after second purchase = %d/%d err=%v", balance, gauge, err)
	}
}

// 从未持有货币的账号没有 account_currency 行：里程读作 0/0，登录照样能发 413。
func TestAccountMileageStateWithoutCurrencyRow(t *testing.T) {
	s, ctx := sqlcTestStore(t)
	account, err := s.DevelopmentAccount(ctx, "mileage-empty")
	if err != nil {
		t.Fatal(err)
	}
	balance, gauge, err := s.AccountMileageState(ctx, account)
	if err != nil {
		t.Fatalf("empty account mileage: %v", err)
	}
	if balance != 0 || gauge != 0 {
		t.Fatalf("empty account mileage = %d/%d，期望 0/0", balance, gauge)
	}
}
