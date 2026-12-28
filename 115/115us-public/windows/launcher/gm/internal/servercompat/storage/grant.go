package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"encoding/json"
	"fmt"
)

// GrantItem is one item handed out by an operator grant.
type GrantItem struct {
	Template uint32 `json:"template"`
	Amount   uint32 `json:"amount"`
}

// Grant is one operator hand-out: cera at the account, gold and items at one
// character. Cera is account-scoped because the client reads it from the
// account's SELECT response, not from character state.
type Grant struct {
	ID        string      `json:"id"`
	AccountID int64       `json:"account_id"`
	Character int64       `json:"character_id,omitempty"`
	Delivery  string      `json:"delivery,omitempty"`
	Cera      int64       `json:"cera,omitempty"`
	Gold      uint32      `json:"gold,omitempty"`
	Items     []GrantItem `json:"items,omitempty"`
	Reason    string      `json:"reason"`
	Operator  string      `json:"operator"`
}

type GrantResult struct {
	Receipt   json.RawMessage
	Character Character
	Cera      uint64
	Applied   bool
}

// MigrateGrants creates the account currency ledger and the operator grant
// audit. Every hand-out is auditable after the fact, and the grant id is the
// primary key, so a repeated run of the same grant cannot pay out twice.
func (s *Store) MigrateGrants(ctx context.Context) error {
	// SQLite 档没有「逐域建表/加列」这一步：account_currency 与 admin_grants
	// 都由服务端的 SQLite 迁移一次建全（见 Store.Migrate 的注释），所以这里无事可做。
	return nil
}

// AccountCera reports an account's balance, creating no row for a read.
func (s *Store) AccountCera(ctx context.Context, account int64) (uint64, error) {
	var cera int64
	e := s.DB.QueryRow(ctx, dbx.Portable(`SELECT coalesce(
 (SELECT cera FROM account_currency WHERE account_id=$1), 0)`).
		Op("读取账号点券"), account).Scan(&cera)
	if e != nil || cera < 0 {
		return 0, e
	}
	return uint64(cera), nil
}

// ApplyGrant pays out one grant in a single transaction and records it.
//
// The grant id is the idempotency key: replaying the same id returns the
// original receipt and pays nothing further, so a retried or double-clicked
// hand-out cannot mint a second payout. Cera cannot go negative, character
// state is only touched through the caller's mutate function (which owns the
// source catalog for gold and items), and every ownership boundary is checked
// inside the transaction.
func (s *Store) ApplyGrant(ctx context.Context, g Grant, mutate func(Character) (json.RawMessage, json.RawMessage, error)) (GrantResult, error) {
	if mutate == nil {
		return s.ApplyManagedGrant(ctx, g, nil)
	}
	return s.ApplyManagedGrant(ctx, g, func(_ dbx.Tx, role Character) (json.RawMessage, json.RawMessage, error) { return mutate(role) })
}

// ApplyManagedGrant 允许管理领域操作在同一审计事务内同步任务或账号材料。
// 回调仅供服务端领域代码调用，不向 UI 暴露事务或 SQL。
// 回调返回 nil 状态表示仅写审计及关联事务数据，不覆盖角色存档。
func (s *Store) ApplyManagedGrant(ctx context.Context, g Grant, mutate func(dbx.Tx, Character) (json.RawMessage, json.RawMessage, error)) (GrantResult, error) {
	var out GrantResult
	if g.ID == "" || g.AccountID == 0 || g.Operator == "" || g.Reason == "" {
		return out, fmt.Errorf("a grant needs an id, an account, an operator and a reason")
	}
	if g.Character == 0 && (g.Gold != 0 || len(g.Items) > 0) {
		return out, fmt.Errorf("gold and items need a character")
	}
	if g.Character != 0 && mutate == nil {
		return out, fmt.Errorf("character payout requires a source-backed mutation")
	}
	tx, e := s.DB.Begin(ctx)
	if e != nil {
		return out, e
	}
	defer tx.Rollback(ctx)

	// The audit row is the idempotency gate, claimed before anything is paid.
	// Checking for an existing grant and then inserting one would be a race:
	// two concurrent attempts at the same id could both pass the check. Here a
	// conflicting insert instead waits for the holder's outcome, so exactly one
	// attempt ever owns the payout, and a rollback releases the id again.
	request, e := json.Marshal(g)
	if e != nil {
		return out, e
	}
	var character any
	if g.Character != 0 {
		character = g.Character
	}
	claim, e := tx.Exec(ctx, dbx.PGOnly("领取发放流水号（幂等闸门）").Lite(`INSERT INTO admin_grants(grant_id,account_id,character_id,request,receipt,operator,reason)
 VALUES(?1,?2,?3,?4,CAST('{}' AS BLOB),?5,?6) ON CONFLICT(grant_id) DO NOTHING`),
		g.ID, g.AccountID, character, request, g.Operator, g.Reason)
	if e != nil {
		return out, fmt.Errorf("grant target is not a known account/character: %w", e)
	}
	if claim.RowsAffected() == 0 {
		// Already recorded: hand back the original receipt, pay nothing.
		var sameRequest bool
		// SQLite 侧这里是逐字节比较（request 列是 BLOB 的 JSON 文本），PostgreSQL 侧是 jsonb 的
		// 语义比较。两边都由同一个 json.Marshal 写出来，同一笔发放必然是同一串字节；万一真不一致，
		// 结果也只是拒绝这笔重复发放（安全的一侧），不会多发。
		if e = tx.QueryRow(ctx, dbx.PGOnly("核对重复流水号").Lite(`SELECT request=?2,receipt FROM admin_grants WHERE grant_id=?1`), g.ID, request).Scan(&sameRequest, &out.Receipt); e != nil {
			return out, e
		}
		if !sameRequest {
			return out, fmt.Errorf("流水号已用于不同发放")
		}
		if out.Cera, e = s.AccountCera(ctx, g.AccountID); e != nil {
			return out, e
		}
		return out, tx.Commit(ctx)
	}

	if g.Cera != 0 {
		// The CHECK keeps a balance from going negative, so a deduction larger
		// than the balance aborts the whole grant rather than clamping.
		if _, e = tx.Exec(ctx, dbx.Portable(`INSERT INTO account_currency(account_id,cera) VALUES($1,0)
 ON CONFLICT (account_id) DO NOTHING`).
			Op("确保点券行存在"), g.AccountID); e != nil {
			return out, e
		}
		// now() 在 SQLite 侧必须写成整数微秒（时间列就是这个表示），见 dbx/sqlite.go 的 DSN 注释。
		if e = tx.QueryRow(ctx, dbx.PGOnly("增减点券").Lite(`UPDATE account_currency SET cera=cera+?2,updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))
 WHERE account_id=?1 RETURNING cera`), g.AccountID, g.Cera).Scan(&out.Cera); e != nil {
			return out, fmt.Errorf("cera adjustment refused (balance would go negative?): %w", e)
		}
	} else if out.Cera, e = s.AccountCera(ctx, g.AccountID); e != nil {
		return out, e
	}

	var receipt json.RawMessage
	if g.Character != 0 {
		r := &out.Character
		// FOR UPDATE 在 SQLite 没有对应语法：写事务由 DSN 的 _txlock=immediate（BEGIN IMMEDIATE）
		// 串行化，谓词与投影一字不改。
		e = tx.QueryRow(ctx, dbx.PGOnly("独占读发放目标角色").Lite(`SELECT id,account_id,wire_id,name,profession,create_request,config_version,state,created_at
 FROM characters WHERE account_id=?1 AND id=?2 AND deleted_at IS NULL`),
			g.AccountID, g.Character).Scan(&r.ID, &r.AccountID, &r.WireID, &r.Name, &r.Profession,
			&r.Request, &r.ConfigVersion, &r.State, &r.CreatedAt)
		if e != nil {
			return out, fmt.Errorf("grant character is not owned by this account: %w", e)
		}
		state, rec, e := mutate(tx, *r)
		if e != nil {
			return out, e
		}
		if (state != nil && !json.Valid(state)) || !json.Valid(rec) {
			return out, fmt.Errorf("invalid grant payload")
		}
		if state != nil {
			if _, e = tx.Exec(ctx, dbx.Portable(`UPDATE characters SET state=$2 WHERE id=$1`).
				Op("写回角色存档"), r.ID, state); e != nil {
				return out, e
			}
			r.State = state
		}
		receipt = rec
	} else {
		receipt, _ = json.Marshal(map[string]any{"cera": out.Cera})
	}

	if _, e = tx.Exec(ctx, dbx.Portable(`UPDATE admin_grants SET receipt=$2 WHERE grant_id=$1`).
		Op("写回发放凭据"), g.ID, receipt); e != nil {
		return out, e
	}
	if e = tx.Commit(ctx); e != nil {
		return out, e
	}
	out.Receipt, out.Applied = receipt, true
	// The roster cache carries character rows; drop it so the next read sees
	// the new balance and bag.
	return out, nil
}

// GrantHistory lists recorded grants, newest first, for audit.
func (s *Store) GrantHistory(ctx context.Context, account int64, limit int) ([]string, error) {
	if limit <= 0 || limit > 500 {
		limit = 50
	}
	rows, e := s.DB.Query(ctx, dbx.Portable(`SELECT grant_id,operator,reason,request,created_at
 FROM admin_grants WHERE account_id=$1 ORDER BY created_at DESC LIMIT $2`).
		Op("读取发放记录"), account, limit)
	if e != nil {
		return nil, e
	}
	defer rows.Close()
	var out []string
	for rows.Next() {
		var id, operator, reason string
		var request json.RawMessage
		var at any
		if e = rows.Scan(&id, &operator, &reason, &request, &at); e != nil {
			return nil, e
		}
		out = append(out, fmt.Sprintf("%v  %-24s by %-12s  %s  %s", at, id, operator, reason, request))
	}
	return out, rows.Err()
}
