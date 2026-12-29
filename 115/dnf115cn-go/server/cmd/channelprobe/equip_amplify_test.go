package main

import (
	"bytes"
	"context"
	"crypto/sha256"
	"database/sql"
	"database/sql/driver"
	"encoding/hex"
	"fmt"
	"os"
	"path/filepath"
	"testing"

	"modernc.org/sqlite"

	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
)

// The pinned modernc sqlite build needs MEMORY journal mode for file-backed
// test statements on this Windows host (same test-only workaround as
// internal/characters/sqlite_test_env_test.go). Production Open is untouched.
func init() {
	sqlite.RegisterConnectionHook(func(conn sqlite.ExecQuerierContext, dsn string) error {
		_, err := conn.ExecContext(context.Background(), "PRAGMA journal_mode=MEMORY", []driver.NamedValue(nil))
		return err
	})
}

const capturedInvestPlainHex = "00000000000c0040a5f605410006050000030000000000000000000000000000"

func capturedInvestPlain(t *testing.T) []byte {
	t.Helper()
	plain, err := hex.DecodeString(capturedInvestPlainHex)
	if err != nil || len(plain) != 32 {
		t.Fatalf("decode captured request: len=%d err=%v", len(plain), err)
	}
	return plain
}

func TestParseInvestRequestCapturedHex(t *testing.T) {
	req, err := parseInvestRequest(capturedInvestPlain(t))
	if err != nil {
		t.Fatalf("parseInvestRequest: %v", err)
	}
	want := investRequest{TargetSpace: 0, Action: 0, TargetSlot: 12, TargetItem: 100050240, SourceSlot: 65, SourceItem: 1286, Option: 3}
	if req != want {
		t.Fatalf("request = %+v, want %+v", req, want)
	}
	bad := capturedInvestPlain(t)
	bad[18] = 1
	if _, err := parseInvestRequest(bad); err == nil {
		t.Fatal("non-zero trailer accepted")
	}
	bad = capturedInvestPlain(t)
	bad[5], bad[6] = 0x41, 0x00
	if _, err := parseInvestRequest(bad); err == nil {
		t.Fatal("same target/source bag slot accepted")
	}
	bad = capturedInvestPlain(t)
	bad[17] = 5
	if _, err := parseInvestRequest(bad); err == nil {
		t.Fatal("option 5 accepted")
	}
}

func TestInvestSuccessLayout(t *testing.T) {
	req, err := parseInvestRequest(capturedInvestPlain(t))
	if err != nil {
		t.Fatalf("parse: %v", err)
	}
	state := gamewire.GrowthState{AmplifyType: 3, AmplifyValue: 5}
	response, err := investSuccess(req, 2, state, packetTrailer[:])
	if err != nil {
		t.Fatalf("investSuccess: %v", err)
	}
	const wantHex = "0100410002000000000000000c00030500000000000000000000000000000000"
	if got := hex.EncodeToString(response); got != wantHex {
		t.Fatalf("response hex = %s\nwant          %s", got, wantHex)
	}
	if refusal := investRefusal(amplifyReasonDefault); !bytes.Equal(refusal, []byte{0, 7, 0}) {
		t.Fatalf("refusal = %x", refusal)
	}

	randomReq := req
	randomReq.Action = randomInvestAction
	randomState := state
	randomState.Reinforcement = 7
	randomResponse, err := investSuccess(randomReq, 0, randomState, packetTrailer[:])
	if err != nil {
		t.Fatalf("investSuccess random: %v", err)
	}
	if randomResponse[1] != 2 || randomResponse[17] != 7 {
		t.Fatalf("random response action/reinforcement = %d/%d", randomResponse[1], randomResponse[17])
	}
	for i := 18; i < len(randomResponse); i++ {
		if randomResponse[i] != 0 {
			t.Fatalf("random response trailer[%d] = %#x, want 0", i, randomResponse[i])
		}
	}
	if _, err := investSuccess(req, 2, gamewire.GrowthState{Reinforcement: 32}, packetTrailer[:]); err == nil {
		t.Fatal("reinforcement 32 accepted")
	}
	if _, err := investSuccess(req, 2, state, make([]byte, 4)); err == nil {
		t.Fatal("short trailer accepted")
	}
}

func TestInvestCommitReplayAndStoredResponse(t *testing.T) {
	ctx := context.Background()
	tempBase := os.Getenv("GOTMPDIR")
	if tempBase == "" {
		tempBase = os.TempDir()
	}
	tempDir, err := os.MkdirTemp(tempBase, "module01-stage3-")
	if err != nil {
		t.Fatalf("create temp dir: %v", err)
	}
	defer os.RemoveAll(tempDir)
	dbPath := filepath.Join(tempDir, "module01-stage3-test.sqlite")
	store, err := characters.Open(dbPath, characters.Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatalf("open store: %v", err)
	}
	if err := store.OpenGameplay(ctx); err != nil {
		store.Close()
		t.Fatalf("OpenGameplay: %v", err)
	}
	if err := store.Close(); err != nil {
		t.Fatalf("close schema store: %v", err)
	}
	// Seed via a separate short-lived connection before reopening the store:
	// the pinned modernc sqlite test hook applies MEMORY journal mode on each
	// connection, so two live connections to the same file would conflict.
	db, err := sql.Open("sqlite", dbPath)
	if err != nil {
		t.Fatalf("open seed db: %v", err)
	}
	db.SetMaxOpenConns(1)
	if _, err := db.Exec(`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,12,100050240,60,'test:module01:target')`); err != nil {
		db.Close()
		t.Fatalf("insert target: %v", err)
	}
	if _, err := db.Exec(`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,65,1286,3)`); err != nil {
		db.Close()
		t.Fatalf("insert book: %v", err)
	}
	if err := db.Close(); err != nil {
		t.Fatalf("close seed db: %v", err)
	}
	store, err = characters.Open(dbPath, characters.Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatalf("reopen store: %v", err)
	}
	defer store.Close()
	if _, err := store.Items(ctx, 2); err != nil {
		t.Fatalf("warm store: %v", err)
	}

	plain := capturedInvestPlain(t)
	req, err := parseInvestRequest(plain)
	if err != nil {
		t.Fatalf("parse: %v", err)
	}
	items, err := store.Items(ctx, 2)
	if err != nil {
		t.Fatalf("Items: %v", err)
	}
	source, ok := findSlotItem(items, 0, 65)
	if !ok || source.Template != 1286 || source.Quantity != 3 {
		t.Fatalf("source = %+v ok=%v", source, ok)
	}
	target, ok := findSlotItem(items, 0, 12)
	if !ok || target.Template != 100050240 || target.ID == 0 {
		t.Fatalf("target = %+v ok=%v", target, ok)
	}
	var base gamewire.ItemRecord
	if len(target.State) == 0 {
		base = gamewire.StoredItemRecord(target)
	} else {
		copy(base[:], target.State)
	}
	state := gamewire.GrowthState{AmplifyType: 3, AmplifyValue: 5}
	after := base
	if err := after.ApplyGrowth(state); err != nil {
		t.Fatalf("ApplyGrowth: %v", err)
	}
	response, err := investSuccess(req, 2, state, packetTrailer[:])
	if err != nil {
		t.Fatalf("investSuccess: %v", err)
	}
	hash := sha256.Sum256(plain)
	key := investOperationKey(2, 67)
	commit := characters.EnhanceCommit{
		CharacterID: 2, OperationKey: key, RequestHash: hash[:],
		TargetItemID: target.ID, TargetTemplate: target.Template, TargetSpace: 0, TargetSlot: 12,
		TargetBefore: base[:], TargetAfter: after[:],
		SourceSlot: 65, SourceTemplate: 1286, SourceBefore: 3, SourceAfter: 2,
		Response: response,
	}
	first, err := store.CommitEnhanceOnce(ctx, commit)
	if err != nil {
		t.Fatalf("CommitEnhanceOnce: %v", err)
	}
	if first.Replayed || !bytes.Equal(first.Response, response) {
		t.Fatalf("first commit replayed=%v response=%x", first.Replayed, first.Response)
	}
	items, err = store.Items(ctx, 2)
	if err != nil {
		t.Fatalf("Items after commit: %v", err)
	}
	source2, _ := findSlotItem(items, 0, 65)
	target2, _ := findSlotItem(items, 0, 12)
	if source2.Quantity != 2 {
		t.Fatalf("remaining books = %d, want 2", source2.Quantity)
	}
	if len(target2.State) != 212 {
		t.Fatalf("target state length = %d, want 212", len(target2.State))
	}
	growth, err := gamewire.StoredItemRecord(target2).Growth()
	if err != nil || growth != state {
		t.Fatalf("target growth = %+v err=%v, want %+v", growth, err, state)
	}

	stored, found, err := store.LookupItemUseReplay(ctx, 2, key, hash[:])
	if err != nil || !found || !bytes.Equal(stored, response) {
		t.Fatalf("LookupItemUseReplay found=%v err=%v stored=%x", found, err, stored)
	}
	// Same commit again must be treated as replay and must not deduct a second book.
	second, err := store.CommitEnhanceOnce(ctx, commit)
	if err != nil || !second.Replayed || !bytes.Equal(second.Response, response) {
		t.Fatalf("replay commit replayed=%v err=%v response=%x", second.Replayed, err, second.Response)
	}
	items, _ = store.Items(ctx, 2)
	source2, _ = findSlotItem(items, 0, 65)
	if source2.Quantity != 2 {
		t.Fatalf("replay deducted book again: quantity=%d", source2.Quantity)
	}
	// Same operation key with different request hash must be refused.
	other := append([]byte(nil), hash[:]...)
	other[0] ^= 1
	commit.RequestHash = other
	if _, err := store.CommitEnhanceOnce(ctx, commit); err == nil {
		t.Fatal("same key with different request hash accepted")
	}

	// Replay lookup happens before catalog validation, so a restarted process
	// can answer the retried request with the stored response without PVF.
	replay := processInvest205(ctx, store, nil, 2, plain, 67, nil)
	if !replay.Committed || !replay.Replayed || !bytes.Equal(replay.Response, response) {
		t.Fatalf("process replay = committed:%v replayed:%v response:%x err:%s", replay.Committed, replay.Replayed, replay.Response, replay.Err)
	}
	if replay.Remaining != 2 || len(replay.TargetState) != 212 || replay.SourceAfter.Quantity != 2 {
		t.Fatalf("replay outcome remaining=%d state_len=%d source_qty=%d", replay.Remaining, len(replay.TargetState), replay.SourceAfter.Quantity)
	}
	// A new frame sequence with the catalog absent must fail with default reason 7.
	fresh := processInvest205(ctx, store, nil, 2, plain, 68, nil)
	if fresh.Committed || fresh.Reason != amplifyReasonDefault || fresh.Err == "" {
		t.Fatalf("fresh no-catalog outcome = %+v", fresh)
	}
	if got := fmt.Sprintf("%x", fresh.Response); got != "" {
		t.Fatalf("rejected outcome has response %s", got)
	}
}
