package database

import (
	"context"
	"dfolan/internal/database/sqlcgen"
	"encoding/json"
	"fmt"
	"math"
)

// SpendAccountMileage 在**同一笔事务**里扣账号里程并改角色状态。
//
// 锁顺序与商城一致（账号货币行 → 角色行）。apply 拿到已加锁的最新角色与里程余额，
// 返回新状态与新余额。这里只服务"消费"，余额不许增加；返还走商城/发放路径。
func (s *Store) SpendAccountMileage(ctx context.Context, account, id int64, version string,
	apply func(Character, uint64, uint64) (json.RawMessage, uint64, error)) (Character, uint64, uint64, error) {
	var role Character
	if apply == nil {
		return role, 0, 0, fmt.Errorf("mileage spend needs an apply function")
	}
	tx, e := s.engine.begin(ctx)
	if e != nil {
		return role, 0, 0, e
	}
	defer tx.rollback(ctx)
	q := tx.queries()
	if e = q.EnsureAccountCurrency(ctx, account); e != nil {
		return role, 0, 0, e
	}
	if _, e = q.LockAccountCurrency(ctx, account); e != nil {
		return role, 0, 0, e
	}
	role, e = lockCharacter(ctx, tx, account, id)
	if e != nil {
		return role, 0, 0, e
	}
	if role.ConfigVersion != version {
		return role, 0, 0, fmt.Errorf("mileage spend source mismatch")
	}
	balance, gauge, e := q.AccountMileageState(ctx, account)
	if e != nil {
		return role, 0, 0, e
	}
	if balance < 0 || gauge < balance {
		return role, 0, 0, fmt.Errorf("invalid account mileage state: balance=%d gauge=%d", balance, gauge)
	}
	state, after, e := apply(role, uint64(balance), uint64(gauge))
	if e != nil {
		return role, 0, 0, e
	}
	if len(state) == 0 || !json.Valid(state) {
		return role, 0, 0, fmt.Errorf("invalid character state JSON")
	}
	if after > uint64(balance) {
		return role, 0, 0, fmt.Errorf("mileage spend cannot raise the balance")
	}
	if e = q.SaveAccountMileage(ctx, account, int64(after), gauge); e != nil {
		return role, 0, 0, e
	}
	if e = q.UpdateCharacterState(ctx, sqlcgen.UpdateCharacterStateParams{CharacterID: id, State: state}); e != nil {
		return role, 0, 0, e
	}
	if e = tx.commit(ctx); e != nil {
		return role, 0, 0, e
	}
	role.State = state
	return role, uint64(balance), uint64(gauge), nil
}

// SaveAccountMileage 写账号里程余额与累计 gauge（余额不得超过 gauge）。
// 账号还没有货币行时先建一行零值，再写入。
func (s *Store) SaveAccountMileage(ctx context.Context, account int64, balance, gauge uint64) error {
	if balance > math.MaxInt64 || gauge > math.MaxInt64 {
		return fmt.Errorf("account mileage exceeds native range")
	}
	if e := s.queries.EnsureAccountCurrency(ctx, account); e != nil {
		return e
	}
	return s.queries.SaveAccountMileage(ctx, account, int64(balance), int64(gauge))
}
