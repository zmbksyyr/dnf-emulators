package main

import (
	"bytes"
	"context"
	"database/sql"
	"encoding/binary"
	"encoding/hex"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"testing"
	"time"

	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"dnflocal/internal/pvf"
)

var upgradeTicketTestCatalog struct {
	once sync.Once
	cat  *catalog.UpgradeTicketCatalog
	err  error
}

func testUpgradeTicketCatalog(t *testing.T) *catalog.UpgradeTicketCatalog {
	t.Helper()
	path := os.Getenv("DNF_AMPLIFY_PVF")
	if path == "" {
		t.Skip("DNF_AMPLIFY_PVF not set")
	}
	upgradeTicketTestCatalog.once.Do(func() {
		archive, err := pvf.LoadArchive(pvf.Options{Path: path, MaxBytes: 2 << 30})
		if err != nil {
			upgradeTicketTestCatalog.err = err
			return
		}
		upgradeTicketTestCatalog.cat, upgradeTicketTestCatalog.err = catalog.ImportUpgradeTicketCatalog(archive)
	})
	if upgradeTicketTestCatalog.err != nil {
		t.Fatalf("load upgrade ticket catalog: %v", upgradeTicketTestCatalog.err)
	}
	return upgradeTicketTestCatalog.cat
}

func buildUpgradeTicketPlain(mode, targetSpace byte, targetSlot int16, targetItem uint32, sourceSlot, protectionSlot int16, nameExtent int, safe byte) []byte {
	plain := make([]byte, (22+nameExtent+3)&^3)
	plain[0] = mode
	plain[1] = targetSpace
	binary.LittleEndian.PutUint16(plain[2:4], uint16(targetSlot))
	binary.LittleEndian.PutUint32(plain[4:8], targetItem)
	plain[8] = 0
	binary.LittleEndian.PutUint16(plain[9:11], uint16(sourceSlot))
	binary.LittleEndian.PutUint16(plain[11:13], uint16(protectionSlot))
	binary.LittleEndian.PutUint32(plain[13:17], uint32(nameExtent))
	binary.LittleEndian.PutUint32(plain[17+nameExtent:21+nameExtent], 0xffffffff)
	plain[21+nameExtent] = safe
	return plain
}

func TestParseUpgradeTicketRequestShapes(t *testing.T) {
	plain := buildUpgradeTicketPlain(1, 3, 14, 100050240, 68, 69, 0, 0)
	if len(plain) != 24 {
		t.Fatalf("plain len = %d, want 24", len(plain))
	}
	req, err := parseUpgradeTicketRequest(plain)
	if err != nil {
		t.Fatalf("parse: %v", err)
	}
	want := upgradeTicketRequest{Mode: 1, TargetSpace: 3, TargetSlot: 14, TargetItem: 100050240, SourceSpace: 0, SourceSlot: 68, ProtectionSlot: 69, NameExtent: 0, Safe: false}
	if req != want {
		t.Fatalf("request = %+v, want %+v", req, want)
	}
	named := buildUpgradeTicketPlain(0, 0, 13, 100100171, 68, -1, 4, 0)
	if len(named) != 28 {
		t.Fatalf("named plain len = %d, want 28", len(named))
	}
	if _, err := parseUpgradeTicketRequest(named); err != nil {
		t.Fatalf("parse named: %v", err)
	}
	cases := map[string]func([]byte) []byte{
		"short":           func(p []byte) []byte { return p[:23] },
		"not aligned":     func(p []byte) []byte { return append(p, 0) },
		"name too big":    func(p []byte) []byte { binary.LittleEndian.PutUint32(p[13:17], 4097); return p },
		"extent mismatch": func(p []byte) []byte { binary.LittleEndian.PutUint32(p[13:17], 5); return p },
		"bad marker":      func(p []byte) []byte { binary.LittleEndian.PutUint32(p[21:25], 0); return p },
		"safe 2":          func(p []byte) []byte { p[25] = 2; return p },
		"padding 1":       func(p []byte) []byte { p[26] = 1; return p },
	}
	for name, mutate := range cases {
		bad := append([]byte(nil), named...)
		if _, err := parseUpgradeTicketRequest(mutate(bad)); err == nil {
			t.Fatalf("%s accepted", name)
		}
	}
}

type upgradeTicketTestSeed struct {
	query string
	args  []any
}

func openUpgradeTicketTestStore(t *testing.T, seeds ...upgradeTicketTestSeed) *characters.Store {
	t.Helper()
	ctx := context.Background()
	tempBase := os.Getenv("GOTMPDIR")
	if tempBase == "" {
		tempBase = os.TempDir()
	}
	dir, err := os.MkdirTemp(tempBase, "module02-stage2-")
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { os.RemoveAll(dir) })
	dbPath := filepath.Join(dir, "upgrade-ticket-test.sqlite")
	store, err := characters.Open(dbPath, characters.Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatal(err)
	}
	if err := store.OpenGameplay(ctx); err != nil {
		store.Close()
		t.Fatal(err)
	}
	if err := store.OpenQuests(ctx); err != nil {
		store.Close()
		t.Fatal(err)
	}
	if err := store.OpenUpgradePotionState(ctx); err != nil {
		store.Close()
		t.Fatal(err)
	}
	if err := store.Close(); err != nil {
		t.Fatal(err)
	}
	db, err := sql.Open("sqlite", dbPath)
	if err != nil {
		t.Fatal(err)
	}
	db.SetMaxOpenConns(1)
	for _, seed := range seeds {
		if _, err := db.Exec(seed.query, seed.args...); err != nil {
			db.Close()
			t.Fatalf("seed %q: %v", seed.query, err)
		}
	}
	if err := db.Close(); err != nil {
		t.Fatal(err)
	}
	store, err = characters.Open(dbPath, characters.Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatal(err)
	}
	if err := store.OpenGameplay(ctx); err != nil {
		store.Close()
		t.Fatal(err)
	}
	if err := store.OpenQuests(ctx); err != nil {
		store.Close()
		t.Fatal(err)
	}
	t.Cleanup(func() { store.Close() })
	return store
}

func seedEquipmentState(slot uint16, template uint32, durability uint16, level byte, ampType byte, ampValue uint16) []byte {
	state := make([]byte, 212)
	binary.LittleEndian.PutUint16(state[0:2], slot)
	binary.LittleEndian.PutUint32(state[2:6], template)
	binary.LittleEndian.PutUint16(state[11:13], durability)
	state[10] = level
	state[19] = ampType
	binary.LittleEndian.PutUint16(state[20:22], ampValue)
	return state
}

func upgradeTicketTestNow() time.Time { return time.Unix(1790000000, 0).UTC() }

func TestProcessUpgradeTicketFixedReinforce7851SuccessAndReplay(t *testing.T) {
	cat := testUpgradeTicketCatalog(t)
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,13,100100171,50,'test:7851')`, nil},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,68,7851,1)`, nil},
	)
	plain := buildUpgradeTicketPlain(0, 0, 13, 100100171, 68, -1, 0, 0)
	out := processUpgradeTicket80(context.Background(), store, cat, 2, 85, "[fighter]", plain, 7, upgradeTicketTestNow(), func(max int) (int, error) { return 0, nil })
	if !out.Committed || out.Replayed || out.Unsupported || out.Rejected || out.Failed {
		t.Fatalf("outcome = %+v", out)
	}
	if !out.Won || out.Method != 1 || out.PreviousLevel != 0 || out.NewLevel != 1 || out.Remaining != 0 || out.FailureResult != 1 || out.OutputFailureResult != 0 {
		t.Fatalf("outcome fields = %+v", out)
	}
	receipt := out.Response
	if len(receipt) != 44 || receipt[0] != 1 || receipt[1] != 0 || receipt[10] != 1 || receipt[11] != 0 || receipt[12] != 0 || receipt[13] != 1 || receipt[14] != 0 {
		t.Fatalf("receipt = %x", receipt)
	}
	if binary.LittleEndian.Uint16(receipt[2:4]) != 68 || binary.LittleEndian.Uint32(receipt[4:8]) != 0 {
		t.Fatalf("receipt source/remaining = %x", receipt[2:8])
	}
	items, err := store.Items(context.Background(), 2)
	if err != nil {
		t.Fatal(err)
	}
	target, ok := findSlotItem(items, 0, 13)
	if !ok || len(target.State) != 212 {
		t.Fatalf("target after = %+v ok=%v", target, ok)
	}
	growth, err := gamewire.StoredItemRecord(target).Growth()
	if err != nil || growth.Reinforcement != 1 || growth.AmplifyType != 0 || growth.AmplifyValue != 0 {
		t.Fatalf("target growth = %+v err=%v", growth, err)
	}
	if _, ok := findSlotItem(items, 0, 68); ok {
		t.Fatal("ticket slot68 still present after consuming last copy")
	}
	// Same frame sequence + same plain must hit replay and return identical bytes.
	replay := processUpgradeTicket80(context.Background(), store, cat, 2, 85, "[fighter]", plain, 7, upgradeTicketTestNow(), func(max int) (int, error) { return 0, nil })
	if !replay.Committed || !replay.Replayed || !bytes.Equal(replay.Response, receipt) {
		t.Fatalf("replay outcome = %+v response=%x", replay, replay.Response)
	}
	// A different request with the same sequence gets a different key and is
	// validated independently (ticket slot is now empty -> rejected).
	other := buildUpgradeTicketPlain(0, 0, 13, 100100171, 68, -1, 0, 0)
	binary.LittleEndian.PutUint16(other[2:4], 13)
	other[0] = 0
	// Alter target slot to 12 to change identity while keeping same sequence.
	binary.LittleEndian.PutUint16(other[2:4], 12)
	otherOut := processUpgradeTicket80(context.Background(), store, cat, 2, 85, "[fighter]", other, 7, upgradeTicketTestNow(), func(max int) (int, error) { return 0, nil })
	if otherOut.Committed || !otherOut.Rejected || len(otherOut.Response) != 4 {
		t.Fatalf("different request same seq outcome = %+v", otherOut)
	}
}

func TestProcessUpgradeTicketFixedAmplify8234AndReject8233(t *testing.T) {
	cat := testUpgradeTicketCatalog(t)
	coatState := seedEquipmentState(14, 100050240, 60, 3, 3, 5)
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,3,14,100050240,60,'test:8234')`, nil},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?, 'seed' FROM items WHERE character_id=2 AND origin='test:8234'`, []any{coatState}},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,68,8234,1),(2,69,8233,1)`, nil},
	)
	plain8233 := buildUpgradeTicketPlain(1, 3, 14, 100050240, 69, -1, 0, 0)
	rejected := processUpgradeTicket80(context.Background(), store, cat, 2, 85, "[fighter]", plain8233, 20, upgradeTicketTestNow(), func(max int) (int, error) { return 0, nil })
	if rejected.Committed || !rejected.Rejected || !strings.Contains(rejected.Err, "would not increase") || hex.EncodeToString(rejected.Response) != "00010000" {
		t.Fatalf("8233 outcome = %+v response=%x", rejected, rejected.Response)
	}
	items, _ := store.Items(context.Background(), 2)
	if q, ok := findSlotItem(items, 0, 69); !ok || q.Quantity != 1 {
		t.Fatalf("rejected 8233 consumed ticket: %+v ok=%v", q, ok)
	}
	plain8234 := buildUpgradeTicketPlain(1, 3, 14, 100050240, 68, -1, 0, 0)
	out := processUpgradeTicket80(context.Background(), store, cat, 2, 85, "[fighter]", plain8234, 21, upgradeTicketTestNow(), func(max int) (int, error) { return 99, nil })
	if !out.Committed || out.Replayed || !out.Won || out.Method != 1 || out.PreviousLevel != 3 || out.NewLevel != 5 || out.FailureResult != 1 || out.OutputFailureResult != 0 {
		t.Fatalf("8234 outcome = %+v", out)
	}
	if out.Response[10] != 1 || out.Response[11] != 3 || out.Response[12] != 0 || out.Response[13] != 5 || out.Response[14] != 3 {
		t.Fatalf("8234 receipt = %x", out.Response)
	}
	items, _ = store.Items(context.Background(), 2)
	target, _ := findSlotItem(items, 3, 14)
	growth, err := gamewire.StoredItemRecord(target).Growth()
	if err != nil || growth.Reinforcement != 5 || growth.AmplifyType != 3 || growth.AmplifyValue != 5 {
		t.Fatalf("8234 target growth = %+v err=%v", growth, err)
	}
	if _, ok := findSlotItem(items, 0, 68); ok {
		t.Fatal("8234 ticket slot68 still present")
	}
}

func TestProcessUpgradeTicketModeMismatchAndFixedProtectionReject(t *testing.T) {
	cat := testUpgradeTicketCatalog(t)
	coatState := seedEquipmentState(14, 100050240, 60, 3, 3, 5)
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,3,14,100050240,60,'test:mismatch'),(2,0,13,100100171,50,'test:target0')`, nil},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?, 'seed' FROM items WHERE character_id=2 AND origin='test:mismatch'`, []any{coatState}},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,68,7851,1),(2,69,8234,1),(2,70,2683432,1)`, nil},
	)
	// 8234 (amplify ticket) on +0 pants without amplification -> state mismatch.
	plain := buildUpgradeTicketPlain(1, 0, 13, 100100171, 69, -1, 0, 0)
	// Request mode0 would mismatch ticket mode1; use mode1 to reach target state check.
	out := processUpgradeTicket80(context.Background(), store, cat, 2, 85, "[fighter]", plain, 30, upgradeTicketTestNow(), func(max int) (int, error) { return 0, nil })
	if out.Committed || !out.Rejected || !strings.Contains(out.Err, "amplification state") {
		t.Fatalf("mode1 on unamplified outcome = %+v", out)
	}
	// 7851 with explicit old protection: fixed tickets must reject protection.
	plainProt := buildUpgradeTicketPlain(0, 3, 14, 100050240, 68, 70, 0, 0)
	out = processUpgradeTicket80(context.Background(), store, cat, 2, 85, "[fighter]", plainProt, 31, upgradeTicketTestNow(), func(max int) (int, error) { return 0, nil })
	if out.Committed || !out.Rejected || !strings.Contains(out.Err, "Fixed tickets do not use protection") {
		t.Fatalf("fixed+protection outcome = %+v", out)
	}
	items, _ := store.Items(context.Background(), 2)
	for _, slot := range []uint16{68, 69, 70} {
		if _, ok := findSlotItem(items, 0, slot); !ok {
			t.Fatalf("rejected request consumed stackable slot %d", slot)
		}
	}
}

func TestProcessUpgradeTicketPortableAmplifyAndPenalty2Failure(t *testing.T) {
	cat := testUpgradeTicketCatalog(t)
	coatState := seedEquipmentState(14, 100050240, 60, 3, 3, 5)
	weaponState := seedEquipmentState(12, 101040031, 60, 10, 0, 0)
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,3,14,100050240,60,'test:portable-amp'),(2,3,12,101040031,60,'test:weapon-p10')`, nil},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?, 'seed' FROM items WHERE character_id=2 AND origin='test:portable-amp'`, []any{coatState}},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?, 'seed' FROM items WHERE character_id=2 AND origin='test:weapon-p10'`, []any{weaponState}},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,68,10004748,1),(2,69,2682844,2)`, nil},
	)
	// 10004748 portable amplify on +3 coat -> row3 100% -> +4, method=0, gold=0.
	plainAmp := buildUpgradeTicketPlain(1, 3, 14, 100050240, 68, -1, 0, 0)
	out := processUpgradeTicket80(context.Background(), store, cat, 2, 85, "[fighter]", plainAmp, 40, upgradeTicketTestNow(), func(max int) (int, error) { return 99999, nil })
	if !out.Committed || !out.Won || out.Method != 0 || out.PreviousLevel != 3 || out.NewLevel != 4 || out.Remaining != 0 || out.OutputFailureResult != 0 {
		t.Fatalf("portable amplify outcome = %+v", out)
	}
	if len(out.Response) != 44 || out.Response[10] != 0 || out.Response[12] != 0 || out.Response[13] != 4 || binary.LittleEndian.Uint16(out.Response[19:21]) != 0xffff || binary.LittleEndian.Uint32(out.Response[21:25]) != 0 {
		t.Fatalf("portable amplify receipt = %x", out.Response)
	}
	if out.Response[25] != coatState[121] || out.Response[26] != coatState[122] {
		t.Fatalf("portable state extension = %x", out.Response[25:37])
	}
	// 2682844 portable reinforce on +10 weapon -> row10 weapon penalty2
	// decrease3; forced roll 99999 misses chance 25000 -> +7, result 2, ticket consumed.
	plainFail := buildUpgradeTicketPlain(0, 3, 12, 101040031, 69, -1, 0, 0)
	fail := processUpgradeTicket80(context.Background(), store, cat, 2, 85, "[fighter]", plainFail, 41, upgradeTicketTestNow(), func(max int) (int, error) { return 99999, nil })
	if !fail.Committed || fail.Won || fail.OutputFailureResult != 2 || fail.PreviousLevel != 10 || fail.NewLevel != 7 || fail.Remaining != 1 {
		t.Fatalf("portable penalty2 failure outcome = %+v", fail)
	}
	if fail.Response[12] != 2 || fail.Response[13] != 7 {
		t.Fatalf("penalty2 receipt = %x", fail.Response)
	}
	items, _ := store.Items(context.Background(), 2)
	weapon, _ := findSlotItem(items, 3, 12)
	growth, err := gamewire.StoredItemRecord(weapon).Growth()
	if err != nil || growth.Reinforcement != 7 {
		t.Fatalf("weapon after penalty2 = %+v err=%v", growth, err)
	}
	ticket, ok := findSlotItem(items, 0, 69)
	if !ok || ticket.Quantity != 1 {
		t.Fatalf("2682844 remaining = %+v ok=%v, want 1", ticket, ok)
	}
}

func TestProcessUpgradeTicketProtectionAndUnsupported2A(t *testing.T) {
	cat := testUpgradeTicketCatalog(t)
	weaponState := seedEquipmentState(12, 101040031, 60, 12, 0, 0)
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,3,12,101040031,60,'test:protect')`, nil},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?, 'seed' FROM items WHERE character_id=2 AND origin='test:protect'`, []any{weaponState}},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,68,2682844,2),(2,69,2683432,2)`, nil},
	)
	// +12 weapon + 2682844 auto-selects old reinforcement protection 2683432
	// (floor0): forced failure triggers protection -> level0, result2, consumes both.
	plain := buildUpgradeTicketPlain(0, 3, 12, 101040031, 68, -1, 0, 0)
	out := processUpgradeTicket80(context.Background(), store, cat, 2, 85, "[fighter]", plain, 50, upgradeTicketTestNow(), func(max int) (int, error) { return 99999, nil })
	if !out.Committed || out.Won || out.OutputFailureResult != 2 || out.NewLevel != 0 || out.ConsumedProtection != 69 || out.Remaining != 1 {
		t.Fatalf("protected failure outcome = %+v", out)
	}
	if out.Response[12] != 2 || binary.LittleEndian.Uint16(out.Response[8:10]) != 69 {
		t.Fatalf("protected receipt = %x", out.Response)
	}
	slots, ok := gamewire.UpgradeTicketSlots(out.Response)
	if !ok || len(slots) != 4 || slots[2] != (gamewire.UpgradeSlotAddress{Space: 0, Slot: 69}) {
		t.Fatalf("protected slots = %+v ok=%v", slots, ok)
	}
	items, _ := store.Items(context.Background(), 2)
	weapon, _ := findSlotItem(items, 3, 12)
	growth, _ := gamewire.StoredItemRecord(weapon).Growth()
	if growth.Reinforcement != 0 {
		t.Fatalf("protected weapon level = %d, want 0", growth.Reinforcement)
	}
	if prot, ok := findSlotItem(items, 0, 69); !ok || prot.Quantity != 1 {
		t.Fatalf("protection remaining = %+v ok=%v, want 1", prot, ok)
	}
	// Unprotected destructive path at +12 must be reported as 2C-unsupported.
	if err := store.Close(); err != nil {
		t.Fatal(err)
	}
	// Reopen a fresh fixture for unsupported checks with +12 weapon and no protection.
	store2 := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,3,12,101040031,60,'test:unsupported')`, nil},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?, 'seed' FROM items WHERE character_id=2 AND origin='test:unsupported'`, []any{weaponState}},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,68,2682844,1)`, nil},
	)
	out = processUpgradeTicket80(context.Background(), store2, cat, 2, 85, "[fighter]", plain, 51, upgradeTicketTestNow(), func(max int) (int, error) { return 99999, nil })
	if out.Committed || !out.Unsupported || len(out.Response) != 4 {
		t.Fatalf("unprotected penalty3 outcome = %+v", out)
	}
	safePlain := buildUpgradeTicketPlain(0, 3, 12, 101040031, 68, -1, 0, 1)
	out = processUpgradeTicket80(context.Background(), store2, cat, 2, 85, "[fighter]", safePlain, 52, upgradeTicketTestNow(), func(max int) (int, error) { return 0, nil })
	if out.Committed || !out.Rejected || out.Unsupported || !strings.Contains(out.Err, "safe upgrade material") {
		t.Fatalf("safe with non-safe material outcome = %+v", out)
	}
	// Paid material 3037 in bag -> 2B normal paid path consumes material and gold.
	if err := store2.Close(); err != nil {
		t.Fatal(err)
	}
	store3 := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO wallets(character_id,gold) VALUES(2,50000000)`, nil},
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,13,100100171,50,'test:paid')`, nil},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,68,3037,100)`, nil},
	)
	paidPlain := buildUpgradeTicketPlain(0, 0, 13, 100100171, 68, -1, 0, 0)
	out = processUpgradeTicket80(context.Background(), store3, cat, 2, 85, "[fighter]", paidPlain, 53, upgradeTicketTestNow(), func(max int) (int, error) { return 0, nil })
	if !out.Committed || !out.Won || !out.Paid || out.Rejected || out.Unsupported || out.GoldCost == 0 || out.Remaining != 90 || out.GoldBefore != 50000000 || out.Chance != 100000 || out.MaterialCount != 10 {
		t.Fatalf("paid material outcome = %+v", out)
	}
}

func TestProcessUpgradeTicketAmplify8236PreservesRandomOptionsAndRawState(t *testing.T) {
	cat := testUpgradeTicketCatalog(t)
	// The stored 212-byte blob intentionally carries a stale slot (12) while
	// the live item is worn at space3 slot14, matching the real item35 fixture.
	staleCoatState := seedEquipmentState(12, 100050240, 60, 3, 3, 5)
	staleCoatState[148] = 0x44
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,3,14,100050240,60,'test:8236-random')`, nil},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?,'seed' FROM items WHERE origin='test:8236-random'`, []any{staleCoatState}},
		upgradeTicketTestSeed{`INSERT INTO item_random_options(item_id,option_count,type0,type1,type2,value10,value11,value12,value20,value21,value22,source) SELECT id,1,73,0,0,10,0,0,63,0,0,'test:random' FROM items WHERE origin='test:8236-random'`, nil},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,69,8236,100)`, nil},
	)
	plain := buildUpgradeTicketPlain(1, 3, 14, 100050240, 69, -1, 0, 0)
	out := processUpgradeTicket80(context.Background(), store, cat, 2, 115, "[fighter]", plain, 60, upgradeTicketTestNow(), func(max int) (int, error) { return 0, nil })
	if !out.Committed || out.Replayed || !out.Won || out.Method != 1 || out.PreviousLevel != 3 || out.NewLevel != 10 || out.Remaining != 99 {
		t.Fatalf("8236 random outcome = %+v", out)
	}
	if len(out.Response) != 44 || out.Response[10] != 1 || out.Response[11] != 3 || out.Response[12] != 0 || out.Response[13] != 10 || binary.LittleEndian.Uint32(out.Response[4:8]) != 99 {
		t.Fatalf("8236 random receipt = %x", out.Response)
	}
	if !bytes.Equal(out.TargetState[0x47:0x53], make([]byte, 0x53-0x47)) {
		t.Fatalf("targetAfter leaked random options into growth state: %x", out.TargetState[0x47:0x53])
	}

	items, err := store.Items(context.Background(), 2)
	if err != nil {
		t.Fatal(err)
	}
	target, ok := findSlotItem(items, 3, 14)
	if !ok || len(target.State) != 212 {
		t.Fatalf("target after = %+v ok=%v", target, ok)
	}
	if binary.LittleEndian.Uint16(target.State[0:2]) != 14 || target.State[10]&0x1f != 10 || target.State[19] != 3 || binary.LittleEndian.Uint16(target.State[20:22]) != 5 {
		t.Fatalf("target growth/identity = %x", target.State[:22])
	}
	if !bytes.Equal(target.State[0x47:0x53], make([]byte, 0x53-0x47)) {
		t.Fatalf("persisted growth random block = %x, want zeros", target.State[0x47:0x53])
	}
	expected := append([]byte(nil), staleCoatState...)
	binary.LittleEndian.PutUint16(expected[0:2], 14)
	for i := 0; i < 212; i++ {
		if i == 0 || i == 1 || i == 10 {
			continue
		}
		if target.State[i] != expected[i] {
			t.Fatalf("persisted state byte %d changed: got %02x want %02x", i, target.State[i], expected[i])
		}
	}
	rec := gamewire.StoredItemRecord(target)
	if rec[0x47] != 1 || rec[0x48] != 73 || rec[0x4b] != 10 || rec[0x4e] != 63 || rec[0x52] != 0xff {
		t.Fatalf("read-side StoredItemRecord lost random options: %x", rec[0x47:0x53])
	}
	if target.RandomOptionCount != 1 || target.RandomOptionTypes[0] != 73 || target.RandomOptionValue1[0] != 10 || target.RandomOptionValue2[0] != 63 {
		t.Fatalf("item_random_options changed: %+v", target)
	}
	if ticket, ok := findSlotItem(items, 0, 69); !ok || ticket.Quantity != 99 {
		t.Fatalf("8236 remaining = %+v ok=%v, want 99", ticket, ok)
	}
}

func TestUpgradeTicketMoveUsesPVFStackableDefinitions(t *testing.T) {
	cat := testUpgradeTicketCatalog(t)
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,67,2682844,1),(2,72,2683432,1),(2,76,10007370,1)`, nil},
	)
	lookup := func(id uint32) (catalog.Item, bool) { return cat.StackableDef(id) }
	ctx := context.Background()
	moves := []struct {
		from, to uint16
		template uint32
	}{
		{67, 75, 2682844},
		{72, 121, 2683432},
		{76, 122, 10007370},
	}
	for _, m := range moves {
		if _, err := store.MoveBagSlotsWith(ctx, 2, m.from, m.to, m.template, 0, 0, lookup); err != nil {
			t.Fatalf("move %d %d->%d rejected: %v", m.template, m.from, m.to, err)
		}
	}
	items, err := store.Items(ctx, 2)
	if err != nil {
		t.Fatal(err)
	}
	for _, want := range []struct {
		slot     uint16
		template uint32
	}{{75, 2682844}, {121, 2683432}, {122, 10007370}} {
		got, ok := findSlotItem(items, 0, want.slot)
		if !ok || got.Template != want.template || got.Quantity != 1 {
			t.Fatalf("after move slot %d = %+v ok=%v, want %d", want.slot, got, ok, want.template)
		}
	}
	if _, err := store.MoveBagSlotsWith(ctx, 2, 121, 70, 2683432, 0, 0, lookup); err == nil || !strings.Contains(err.Error(), "not allowed in this bag slot") {
		t.Fatalf("material 2683432 move 121->70 err=%v, want page rejection", err)
	}
	if _, err := store.MoveBagSlotsWith(ctx, 2, 122, 80, 10007370, 0, 0, lookup); err == nil || !strings.Contains(err.Error(), "not allowed in this bag slot") {
		t.Fatalf("material 10007370 move 122->80 err=%v, want page rejection", err)
	}
}
