package database

import (
	"context"
	"dfolan/internal/crystal"
	"dfolan/internal/database/sqlcgen"
	"dfolan/internal/inventory"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"log"
	"time"
)

// Account material storage keeps nineteen account-shared material
// stacks per account. The client pins seventeen to list 35 at 363..379
// and two radiant souls to list 42 at 0..1; see
// docs/protocol/next43-account-material-storage.md.
func (s *Store) MigrateAccountMaterials(ctx context.Context) error {
	return s.execMigration(ctx, "0017_account_materials.sql")
}

// AccountMaterials returns the stored counts document, or NULL when the
// account never used the storage.
func (s *Store) AccountMaterials(ctx context.Context, account int64) (json.RawMessage, error) {
	raw, e := s.queries.AccountMaterials(ctx, account)
	if e != nil {
		return nil, e
	}
	return mergeAccountCommonMaterials(ctx, s.queries, account, raw)
}

// CommitAccountMaterialSweep atomically rewrites one character's state and
// the owning account's material counts. Unlike CommitCharacterEvent it takes
// no event key: a sweep is a pure function of current state (once the stacks
// move out of the bag nothing is left to sweep), so replaying it cannot
// double-apply.
func (s *Store) CommitAccountMaterialSweep(ctx context.Context, account, id int64, version string, apply func(Character, json.RawMessage) (json.RawMessage, json.RawMessage, error)) (Character, json.RawMessage, error) {
	return s.CommitAccountMaterialSweepWithLedger(ctx, account, id, version,
		func(current Character, counts json.RawMessage, _ crystal.LedgerRecorder) (json.RawMessage, json.RawMessage, error) {
			return apply(current, counts)
		})
}

// CommitAccountMaterialSweepWithLedger is CommitAccountMaterialSweep plus a
// recorder: rows inserted by it share the sweep transaction, so the balance
// move and the ledger row commit or roll back together. An insert failure
// aborts the sweep instead of leaving a balance change without its row.
func (s *Store) CommitAccountMaterialSweepWithLedger(ctx context.Context, account, id int64, version string,
	apply func(Character, json.RawMessage, crystal.LedgerRecorder) (json.RawMessage, json.RawMessage, error)) (Character, json.RawMessage, error) {
	var role Character
	decoded, e := hex.DecodeString(version)
	if e != nil || len(decoded) != 32 || apply == nil {
		return role, nil, fmt.Errorf("invalid account material sweep")
	}
	tx, e := s.engine.begin(ctx)
	if e != nil {
		return role, nil, e
	}
	defer tx.rollback(ctx)
	role, e = lockCharacter(ctx, tx, account, id)
	if e != nil {
		return role, nil, e
	}
	if role.ConfigVersion != version {
		return role, nil, fmt.Errorf("account material sweep source mismatch")
	}
	if e = tx.queries().InitializeAccountMaterials(ctx, account); e != nil {
		return role, nil, e
	}
	counts, e := tx.queries().LockAccountMaterials(ctx, account)
	if e != nil {
		return role, nil, e
	}
	counts, e = mergeAccountCommonMaterials(ctx, tx.queries(), account, counts)
	if e != nil {
		return role, nil, e
	}
	var ledgerErr error
	record := func(entry crystal.LedgerEntry) {
		if ledgerErr != nil {
			return
		}
		if err := insertCrystalLedger(ctx, tx, entry); err != nil {
			ledgerErr = err
		}
	}
	state, updated, e := apply(role, counts, record)
	if e != nil {
		return role, nil, e
	}
	if ledgerErr != nil {
		log.Printf("crystal_ledger_write_failed account=%d: %v", account, ledgerErr)
		return role, nil, ledgerErr
	}
	if !json.Valid(state) || !json.Valid(updated) {
		return role, nil, fmt.Errorf("invalid account material JSON")
	}
	if e = tx.queries().UpdateCharacterState(ctx, sqlcgen.UpdateCharacterStateParams{CharacterID: id, State: state}); e != nil {
		return role, nil, e
	}
	legacy, e := saveAccountCommonMaterials(ctx, tx.queries(), account, updated)
	if e != nil {
		return role, nil, e
	}
	if e = tx.queries().SaveAccountMaterials(ctx, sqlcgen.SaveAccountMaterialsParams{AccountID: account, Counts: legacy}); e != nil {
		return role, nil, e
	}
	if e = tx.commit(ctx); e != nil {
		return role, nil, e
	}
	role.State = state
	return role, updated, nil
}

// LoadAccountMaterials returns the merged account material document. An
// account that never wrote the row reads as the empty document: balance-style
// callers must see zero, not an absence error.
func (s *Store) LoadAccountMaterials(ctx context.Context, account int64) (inventory.AccountMaterials, error) {
	raw, e := s.AccountMaterials(ctx, account)
	if e != nil {
		if isNoRows(e) {
			return inventory.NewAccountMaterials(), nil
		}
		return inventory.NewAccountMaterials(), e
	}
	return inventory.ReadAccountMaterials(raw)
}

// MutateAccountMaterials runs one read-modify-write of the account material
// document inside a single transaction that holds the account material row
// lock (SQLite BEGIN IMMEDIATE / PostgreSQL SELECT ... FOR UPDATE). The lock is
// the compare-and-write boundary: a concurrent character on the same account
// cannot interleave between the read and the save, so callers must not read the
// document outside this transaction and write it back later.
func (s *Store) MutateAccountMaterials(ctx context.Context, account int64, apply func(inventory.AccountMaterials) (inventory.AccountMaterials, error)) (inventory.AccountMaterials, error) {
	return s.MutateAccountMaterialsWithLedger(ctx, account, func(m inventory.AccountMaterials, _ crystal.LedgerRecorder) (inventory.AccountMaterials, error) {
		return apply(m)
	})
}

const insertCrystalLedgerSQL = `INSERT INTO crystal_ledger
 (account_id, tier, template, direction, amount, source, week_key, ref, created_at)
 VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)`

func insertCrystalLedger(ctx context.Context, tx txHandle, entry crystal.LedgerEntry) error {
	return tx.execArgs(ctx, insertCrystalLedgerSQL,
		entry.AccountID, entry.Tier, entry.Template, entry.Direction, entry.Amount,
		entry.Source, entry.WeekKey, entry.Ref, entry.CreatedAt.UTC().Format(time.RFC3339))
}

// MutateAccountMaterialsWithLedger is MutateAccountMaterials plus a recorder.
// The recorder inserts into crystal_ledger on the same transaction, so the
// balance write and its ledger row commit (or roll back) together. A failed
// insert aborts the mutation instead of leaving a balance change unrecorded.
func (s *Store) MutateAccountMaterialsWithLedger(ctx context.Context, account int64, apply func(inventory.AccountMaterials, crystal.LedgerRecorder) (inventory.AccountMaterials, error)) (inventory.AccountMaterials, error) {
	empty := inventory.NewAccountMaterials()
	if account <= 0 || apply == nil {
		return empty, fmt.Errorf("invalid account material mutation")
	}
	tx, e := s.engine.begin(ctx)
	if e != nil {
		return empty, e
	}
	defer tx.rollback(ctx)
	if e = tx.queries().InitializeAccountMaterials(ctx, account); e != nil {
		return empty, e
	}
	raw, e := tx.queries().LockAccountMaterials(ctx, account)
	if e != nil {
		return empty, e
	}
	raw, e = mergeAccountCommonMaterials(ctx, tx.queries(), account, raw)
	if e != nil {
		return empty, e
	}
	current, e := inventory.ReadAccountMaterials(raw)
	if e != nil {
		return empty, e
	}
	var ledgerErr error
	record := func(entry crystal.LedgerEntry) {
		if ledgerErr != nil {
			return
		}
		if err := insertCrystalLedger(ctx, tx, entry); err != nil {
			ledgerErr = err
		}
	}
	next, e := apply(current, record)
	if e != nil {
		return empty, e
	}
	if ledgerErr != nil {
		log.Printf("crystal_ledger_write_failed account=%d: %v", account, ledgerErr)
		return empty, ledgerErr
	}
	updated, e := next.Save()
	if e != nil {
		return empty, e
	}
	legacy, e := saveAccountCommonMaterials(ctx, tx.queries(), account, updated)
	if e != nil {
		return empty, e
	}
	if e = tx.queries().SaveAccountMaterials(ctx, sqlcgen.SaveAccountMaterialsParams{AccountID: account, Counts: legacy}); e != nil {
		return empty, e
	}
	if e = tx.commit(ctx); e != nil {
		return empty, e
	}
	return next, nil
}

// AppendCrystalLedger writes rows that do not move the balance, e.g. the
// overflow-mail trace. It uses its own transaction; callers log the error and
// keep the already delivered mail.
func (s *Store) AppendCrystalLedger(ctx context.Context, entries []crystal.LedgerEntry) error {
	if len(entries) == 0 {
		return nil
	}
	tx, e := s.engine.begin(ctx)
	if e != nil {
		return e
	}
	defer tx.rollback(ctx)
	for _, entry := range entries {
		if e := insertCrystalLedger(ctx, tx, entry); e != nil {
			return e
		}
	}
	return tx.commit(ctx)
}
