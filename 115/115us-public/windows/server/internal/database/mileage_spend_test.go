package database

import (
	"encoding/json"
	"errors"
	"strings"
	"testing"
)

// 里程消费与角色状态必须同生共死：回调里的状态与扣减后的余额一起提交。
func TestSpendAccountMileageDeductsAndUpdatesState(t *testing.T) {
	s, ctx := sqlcTestStore(t)
	account, err := s.DevelopmentAccount(ctx, "mileage-spend")
	if err != nil {
		t.Fatal(err)
	}
	role, err := s.CreateCharacter(ctx, Character{AccountID: account, Name: "MileageSpend",
		Request: []byte{0}, ConfigVersion: strings.Repeat("b", 64), State: json.RawMessage(`{"gold":7}`)}, 24)
	if err != nil {
		t.Fatal(err)
	}
	if err = s.SaveAccountMileage(ctx, account, 100, 140); err != nil {
		t.Fatal(err)
	}
	saved, before, gauge, err := s.SpendAccountMileage(ctx, account, role.ID, role.ConfigVersion,
		func(current Character, balance, mileageGauge uint64) (json.RawMessage, uint64, error) {
			if balance != 100 || mileageGauge != 140 {
				t.Fatalf("回调余额 = %d/%d，期望 100/140", balance, mileageGauge)
			}
			return json.RawMessage(`{"gold":7,"pass":500}`), balance - 25, nil
		})
	if err != nil {
		t.Fatal(err)
	}
	if before != 100 || gauge != 140 {
		t.Fatalf("扣减前 = %d/%d，期望 100/140", before, gauge)
	}
	if !strings.Contains(string(saved.State), `"pass":500`) {
		t.Fatalf("角色状态没有落库：%s", saved.State)
	}
	if balance, mileageGauge, err := s.AccountMileageState(ctx, account); err != nil || balance != 75 || mileageGauge != 140 {
		t.Fatalf("里程 = %d/%d err=%v，期望 75/140", balance, mileageGauge, err)
	}

	// 回调报错：整笔回滚，余额与状态都不变。
	if _, _, _, err = s.SpendAccountMileage(ctx, account, role.ID, role.ConfigVersion,
		func(Character, uint64, uint64) (json.RawMessage, uint64, error) {
			return json.RawMessage(`{"gold":7,"pass":999}`), 0, errors.New("spend rejected by test")
		}); err == nil {
		t.Fatal("回调报错必须向上返回")
	}
	if balance, _, err := s.AccountMileageState(ctx, account); err != nil || balance != 75 {
		t.Fatalf("回滚后里程 = %d err=%v，期望 75", balance, err)
	}
	roles, err := s.Characters(ctx, account)
	if err != nil || len(roles) != 1 || strings.Contains(string(roles[0].State), `"pass":999`) {
		t.Fatalf("回滚后状态被改了：%+v err=%v", roles, err)
	}

	// 余额只许减：回调想加钱必须被拒，且不落库。
	if _, _, _, err = s.SpendAccountMileage(ctx, account, role.ID, role.ConfigVersion,
		func(Character, uint64, uint64) (json.RawMessage, uint64, error) {
			return json.RawMessage(`{"gold":7}`), 76, nil
		}); err == nil {
		t.Fatal("提高里程余额必须被拒")
	}
	if balance, _, err := s.AccountMileageState(ctx, account); err != nil || balance != 75 {
		t.Fatalf("拒绝后里程 = %d err=%v，期望 75", balance, err)
	}
}
