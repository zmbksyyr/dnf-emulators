package main

import (
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/binary"
	"encoding/hex"
	"os"
	"strings"
	"sync"
	"testing"
	"time"

	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"dnflocal/internal/pvf"
	"golang.org/x/text/encoding/simplifiedchinese"
)

var forgeTestCatalogMain struct {
	once sync.Once
	cat  *catalog.ForgeCatalog
	err  error
}

func testForgeMainCatalog(t *testing.T) *catalog.ForgeCatalog {
	t.Helper()
	path := os.Getenv("DNF_AMPLIFY_PVF")
	if path == "" {
		t.Skip("DNF_AMPLIFY_PVF not set")
	}
	forgeTestCatalogMain.once.Do(func() {
		archive, err := pvf.LoadArchive(pvf.Options{Path: path, MaxBytes: 2 << 30})
		if err != nil {
			forgeTestCatalogMain.err = err
			return
		}
		forgeTestCatalogMain.cat, forgeTestCatalogMain.err = catalog.ImportForgeCatalog(archive)
	})
	if forgeTestCatalogMain.err != nil {
		t.Fatalf("ImportForgeCatalog: %v", forgeTestCatalogMain.err)
	}
	return forgeTestCatalogMain.cat
}

func buildForgePlain(space byte, slot int16, item uint32, materialSlot int16, mode byte, nameExtent int) []byte {
	plain := make([]byte, (15+nameExtent+3)&^3)
	plain[0] = space
	binary.LittleEndian.PutUint16(plain[1:3], uint16(slot))
	binary.LittleEndian.PutUint32(plain[3:7], item)
	binary.LittleEndian.PutUint16(plain[7:9], uint16(materialSlot))
	binary.LittleEndian.PutUint32(plain[9:13], uint32(nameExtent))
	plain[13+nameExtent] = mode
	plain[14+nameExtent] = 0
	return plain
}

func forgeTestNow() time.Time { return time.Unix(1790000000, 0).UTC() }

func seedForgeTargetState(slot uint16, template uint32, durability uint16, level byte) []byte {
	state := make([]byte, 212)
	binary.LittleEndian.PutUint16(state[0:2], slot)
	binary.LittleEndian.PutUint32(state[2:6], template)
	binary.LittleEndian.PutUint16(state[11:13], durability)
	state[10] = 3 // reinforcement must survive forging untouched
	state[14] = 2 // card metadata
	binary.LittleEndian.PutUint32(state[14:18], 0x04030201)
	state[19] = 2
	binary.LittleEndian.PutUint16(state[20:22], 5)
	state[24] = 0xaa
	state[56], state[57], state[58], state[59] = 0x10, 0x20, 0x30, 0x40
	for i := 71; i <= 83; i++ {
		state[i] = byte(0x40 + i)
	}
	state[121], state[122] = 0x55, 0x66
	state[148] = 7
	state[87] = level
	return state
}

func readForgeTargetLevel(t *testing.T, store *characters.Store, space byte, slot uint16) (byte, []byte, bool) {
	t.Helper()
	items, err := store.Items(context.Background(), 2)
	if err != nil {
		t.Fatal(err)
	}
	it, ok := findSlotItem(items, space, slot)
	if !ok || len(it.State) != 212 {
		return 0, nil, false
	}
	return it.State[87], append([]byte(nil), it.State...), true
}

func readForgeMaterial(t *testing.T, store *characters.Store, slot uint16) (uint32, bool) {
	t.Helper()
	items, err := store.Items(context.Background(), 2)
	if err != nil {
		t.Fatal(err)
	}
	it, ok := findSlotItem(items, 0, slot)
	if !ok {
		return 0, false
	}
	return it.Quantity, true
}

func TestParseForge430Shapes(t *testing.T) {
	plain := buildForgePlain(0, 2, 104030195, 71, 0, 0)
	if len(plain) != 16 {
		t.Fatalf("plain len = %d, want 16", len(plain))
	}
	req, err := parseForge430(plain)
	if err != nil {
		t.Fatalf("parse: %v", err)
	}
	want := forge430Request{Space: 0, Slot: 2, Item: 104030195, MaterialSlot: 71, NameExtent: 0, Mode: 0, MaterialSpace: 0}
	if req != want {
		t.Fatalf("request = %+v want %+v", req, want)
	}
	named := buildForgePlain(3, 14, 100050240, 72, 1, 4)
	if len(named) != 20 {
		t.Fatalf("named len = %d, want 20", len(named))
	}
	if _, err := parseForge430(named); err != nil {
		t.Fatalf("parse named: %v", err)
	}
	cases := map[string]func([]byte) []byte{
		"short":          func(p []byte) []byte { return p[:15] },
		"not aligned":    func(p []byte) []byte { return append(p, 0) },
		"num too big":    func(p []byte) []byte { binary.LittleEndian.PutUint32(p[9:13], 4097); return p },
		"extent bad":     func(p []byte) []byte { binary.LittleEndian.PutUint32(p[9:13], 5); return p },
		"bad space":      func(p []byte) []byte { p[0] = 1; return p },
		"bad mode":       func(p []byte) []byte { p[13] = 2; return p },
		"material space": func(p []byte) []byte { p[14] = 1; return p },
		"negative slot":  func(p []byte) []byte { binary.LittleEndian.PutUint16(p[1:3], 0xffff); return p },
	}
	for name, mutate := range cases {
		bad := append([]byte(nil), plain...)
		if _, err := parseForge430(mutate(bad)); err == nil {
			t.Fatalf("%s accepted", name)
		}
	}
	badNamed := append([]byte(nil), named...)
	badNamed[19] = 1
	if _, err := parseForge430(badNamed); err == nil {
		t.Fatal("named trailing padding accepted")
	}
}

func TestProcessForge430NormalMaterialAllLevels(t *testing.T) {
	cat := testForgeMainCatalog(t)
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,2,104030195,45,'test:forge-normal')`, nil},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,71,3326,500)`, nil},
	)
	if _, _, ok := readForgeTargetLevel(t, store, 0, 2); ok {
		t.Fatal("new weapon unexpectedly has item_growth row before first forge")
	}
	plain := buildForgePlain(0, 2, 104030195, 71, 0, 0)
	wantCounts := []uint32{24, 26, 29, 31, 34, 36, 39, 41}
	wantWeights := []int{10000, 5000, 5000, 3000, 3000, 1500, 1500, 750}
	remaining := uint32(500)
	for level := 0; level < 8; level++ {
		remaining -= wantCounts[level]
		out := processForge430(context.Background(), store, cat, 2, 115, "[gunner]", 0, plain, uint16(level+1), forgeTestNow(), func(max int) (int, error) { return 0, nil })
		if !out.Committed || out.Replayed || out.Rejected || out.Failed {
			t.Fatalf("level %d outcome = %+v", level, out)
		}
		if out.Path != "normal" || out.Weight != wantWeights[level] || !out.Won || out.PreviousLevel != byte(level) || out.NewLevel != byte(level+1) || out.Remaining != remaining {
			t.Fatalf("level %d outcome fields = %+v", level, out)
		}
		if len(out.Response) != 16 || out.Response[0] != 1 || out.Response[7] != byte(level) || out.Response[8] != 0 || out.Response[9] != byte(level+1) || binary.LittleEndian.Uint32(out.Response[3:7]) != remaining || binary.LittleEndian.Uint16(out.Response[1:3]) != 71 || out.Response[10] != 0 || binary.LittleEndian.Uint16(out.Response[11:13]) != 2 {
			t.Fatalf("level %d receipt = %x", level, out.Response)
		}
		gotLevel, state, ok := readForgeTargetLevel(t, store, 0, 2)
		if !ok || gotLevel != byte(level+1) || len(state) != 212 {
			t.Fatalf("level %d target level=%d state_len=%d ok=%v", level, gotLevel, len(state), ok)
		}
		gotMat, exists := readForgeMaterial(t, store, 71)
		if !exists || gotMat != remaining {
			t.Fatalf("level %d material=%d exists=%v want=%d", level, gotMat, exists, remaining)
		}
	}
	// Replaying the last frame sequence and body must return the stored receipt
	// without consuming another 41 strong breaths.
	replay := processForge430(context.Background(), store, cat, 2, 115, "[gunner]", 0, plain, 8, forgeTestNow(), func(max int) (int, error) { return 0, nil })
	if !replay.Committed || !replay.Replayed || replay.Rejected || replay.Failed {
		t.Fatalf("replay outcome = %+v", replay)
	}
	if replay.NewLevel != 8 || replay.Remaining != 240 || !replay.Won || replay.Won != true {
		t.Fatalf("replay fields = %+v", replay)
	}
	if gotMat, ok := readForgeMaterial(t, store, 71); !ok || gotMat != 240 {
		t.Fatalf("material after replay = %d ok=%v, want 240", gotMat, ok)
	}
	if replayKey := forgeOperationKey(2, 8, make([]byte, 32)); !strings.HasPrefix(replayKey, "forge:2:8:") {
		t.Fatalf("operation key = %q", replayKey)
	}
}

func TestProcessForge430NormalFailureAndStatePreserved(t *testing.T) {
	cat := testForgeMainCatalog(t)
	initial := seedForgeTargetState(2, 104030195, 45, 3)
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,2,104030195,45,'test:forge-state')`, nil},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?, 'seed' FROM items WHERE character_id=2 AND origin='test:forge-state'`, []any{initial}},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,71,3326,500)`, nil},
	)
	plain := buildForgePlain(0, 2, 104030195, 71, 0, 0)
	// b=3 weight is 3000; roll == weight is a normal forging failure.
	failed := processForge430(context.Background(), store, cat, 2, 115, "[gunner]", 0, plain, 10, forgeTestNow(), func(max int) (int, error) { return 3000, nil })
	if !failed.Committed || failed.Replayed || failed.Won || failed.Path != "normal" || failed.Weight != 3000 || failed.Roll != 3000 || failed.PreviousLevel != 3 || failed.NewLevel != 3 || failed.Remaining != 469 {
		t.Fatalf("failure outcome = %+v", failed)
	}
	if len(failed.Response) != 16 || failed.Response[7] != 3 || failed.Response[8] != 1 || failed.Response[9] != 3 || binary.LittleEndian.Uint32(failed.Response[3:7]) != 469 {
		t.Fatalf("failure receipt = %x", failed.Response)
	}
	lv, state, ok := readForgeTargetLevel(t, store, 0, 2)
	if !ok || lv != 3 || !bytes.Equal(state, initial) {
		t.Fatalf("after failure level=%d ok=%v state_diff=%v", lv, ok, !bytes.Equal(state, initial))
	}
	// Retry: roll 2999 < 3000 upgrades to +4 and only byte 87 changes.
	won := processForge430(context.Background(), store, cat, 2, 115, "[gunner]", 0, plain, 11, forgeTestNow(), func(max int) (int, error) { return 2999, nil })
	if !won.Committed || !won.Won || won.PreviousLevel != 3 || won.NewLevel != 4 || won.Remaining != 438 {
		t.Fatalf("retry outcome = %+v", won)
	}
	lv, state, ok = readForgeTargetLevel(t, store, 0, 2)
	if !ok || lv != 4 {
		t.Fatalf("after retry level=%d ok=%v", lv, ok)
	}
	wantState := append([]byte(nil), initial...)
	wantState[87] = 4
	if !bytes.Equal(state, wantState) {
		for i := 0; i < 212; i++ {
			if state[i] != wantState[i] {
				t.Fatalf("state byte %d changed to %02x want %02x", i, state[i], wantState[i])
			}
		}
	}
	// Replaying the failed receipt must not consume another 31 breaths.
	replayFailed := processForge430(context.Background(), store, cat, 2, 115, "[gunner]", 0, plain, 10, forgeTestNow(), func(max int) (int, error) { return 0, nil })
	if !replayFailed.Committed || !replayFailed.Replayed || !bytes.Equal(replayFailed.Response, failed.Response) {
		t.Fatalf("failure replay = %+v", replayFailed)
	}
	if got, ok := readForgeMaterial(t, store, 71); !ok || got != 438 {
		t.Fatalf("material after failure replay = %d ok=%v want 438", got, ok)
	}
}

func TestProcessForge430FixedTicketToEightAndReplay(t *testing.T) {
	cat := testForgeMainCatalog(t)
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,2,104030195,45,'test:forge-fixed')`, nil},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,72,490027244,1)`, nil},
	)
	plain := buildForgePlain(0, 2, 104030195, 72, 1, 0)
	out := processForge430(context.Background(), store, cat, 2, 115, "[gunner]", 0, plain, 20, forgeTestNow(), func(max int) (int, error) { return 9999, nil })
	if !out.Committed || out.Replayed || !out.Won || out.Path != "fixed" || out.Weight != 10000 || out.Roll != 9999 || out.PreviousLevel != 0 || out.NewLevel != 8 || out.Remaining != 0 {
		t.Fatalf("fixed outcome = %+v", out)
	}
	wantReceipt := []byte{1, 72, 0, 0, 0, 0, 0, 0, 0, 8, 0, 2, 0, 0, 0, 0}
	if !bytes.Equal(out.Response, wantReceipt) {
		t.Fatalf("fixed receipt = %x want %x", out.Response, wantReceipt)
	}
	lv, _, ok := readForgeTargetLevel(t, store, 0, 2)
	if !ok || lv != 8 {
		t.Fatalf("fixed target level=%d ok=%v", lv, ok)
	}
	if _, exists := readForgeMaterial(t, store, 72); exists {
		t.Fatal("fixed ticket still present after consuming last copy")
	}
	replay := processForge430(context.Background(), store, cat, 2, 115, "[gunner]", 0, plain, 20, forgeTestNow(), func(max int) (int, error) { return 0, nil })
	if !replay.Committed || !replay.Replayed || !bytes.Equal(replay.Response, wantReceipt) || replay.NewLevel != 8 || replay.Remaining != 0 {
		t.Fatalf("fixed replay = %+v response=%x", replay, replay.Response)
	}
	if _, exists := readForgeMaterial(t, store, 72); exists {
		t.Fatal("fixed ticket resurrected on replay")
	}
	h := sha256.Sum256(plain)
	cached, hit, err := store.LookupItemUseReplay(context.Background(), 2, forgeOperationKey(2, 20, h[:]), h[:])
	if err != nil || !hit || !bytes.Equal(cached, wantReceipt) {
		t.Fatalf("replay row lookup: hit=%v err=%v cached=%x", hit, err, cached)
	}
}

func TestProcessForge430PortableForgeAndMaxReject(t *testing.T) {
	cat := testForgeMainCatalog(t)
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,2,104030195,45,'test:forge-portable')`, nil},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,73,490026597,2)`, nil},
	)
	plain := buildForgePlain(0, 2, 104030195, 73, 1, 0)
	first := processForge430(context.Background(), store, cat, 2, 115, "[gunner]", 0, plain, 30, forgeTestNow(), func(max int) (int, error) { return 0, nil })
	if !first.Committed || first.Path != "portable" || !first.Won || first.Weight != 10000 || first.PreviousLevel != 0 || first.NewLevel != 1 || first.Remaining != 1 {
		t.Fatalf("portable first = %+v", first)
	}
	second := processForge430(context.Background(), store, cat, 2, 115, "[gunner]", 0, plain, 31, forgeTestNow(), func(max int) (int, error) { return 5000, nil })
	if !second.Committed || second.Path != "portable" || second.Won || second.Weight != 5000 || second.Roll != 5000 || second.PreviousLevel != 1 || second.NewLevel != 1 || second.Remaining != 0 || len(second.Response) != 16 || second.Response[8] != 1 || second.Response[9] != 1 {
		t.Fatalf("portable second = %+v", second)
	}
	if _, exists := readForgeMaterial(t, store, 73); exists {
		t.Fatal("portable forge still present after consuming last copy")
	}
	// A portable forge at +8 is rejected with 4B and cannot consume the new copy.
	lv, state, _ := readForgeTargetLevel(t, store, 0, 2)
	if lv != 1 {
		t.Fatalf("portable target level = %d, want 1", lv)
	}
	state[87] = 8
	store2 := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,2,104030195,45,'test:forge-portable-max')`, nil},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?, 'seed' FROM items WHERE character_id=2 AND origin='test:forge-portable-max'`, []any{state}},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,73,490026597,1)`, nil},
	)
	atMax := processForge430(context.Background(), store2, cat, 2, 115, "[gunner]", 0, plain, 32, forgeTestNow(), func(max int) (int, error) { return 0, nil })
	if atMax.Committed || !atMax.Rejected || len(atMax.Response) != 4 || hex.EncodeToString(atMax.Response) != "00010000" {
		t.Fatalf("portable at max = %+v response=%x", atMax, atMax.Response)
	}
	if got, ok := readForgeMaterial(t, store2, 73); !ok || got != 1 {
		t.Fatalf("portable at max consumed material: qty=%d ok=%v", got, ok)
	}
}

func TestProcessForge430RejectNonWeaponAndWrongMaterial(t *testing.T) {
	cat := testForgeMainCatalog(t)
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,2,100050240,60,'test:forge-coat')`, nil},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,71,3326,500),(2,74,8236,1)`, nil},
	)
	coat := buildForgePlain(0, 2, 100050240, 71, 0, 0)
	out := processForge430(context.Background(), store, cat, 2, 115, "[gunner]", 0, coat, 40, forgeTestNow(), func(max int) (int, error) { return 0, nil })
	if out.Committed || !out.Rejected || len(out.Response) != 4 {
		t.Fatalf("coat forge = %+v", out)
	}
	if got, ok := readForgeMaterial(t, store, 71); !ok || got != 500 {
		t.Fatalf("coat rejection consumed breath: %d ok=%v", got, ok)
	}
	weaponStore := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,2,104030195,45,'test:forge-wrongmat')`, nil},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,74,8236,1)`, nil},
	)
	wrong := buildForgePlain(0, 2, 104030195, 74, 0, 0)
	bad := processForge430(context.Background(), weaponStore, cat, 2, 115, "[gunner]", 0, wrong, 41, forgeTestNow(), func(max int) (int, error) { return 0, nil })
	if bad.Committed || !bad.Rejected || len(bad.Response) != 4 {
		t.Fatalf("wrong material forge = %+v", bad)
	}
	if got, ok := readForgeMaterial(t, weaponStore, 74); !ok || got != 1 {
		t.Fatalf("wrong material rejection consumed ticket: %d ok=%v", got, ok)
	}
}

func TestProcessForge430OptimisticCommitRollsBack(t *testing.T) {
	initial := seedForgeTargetState(2, 104030195, 45, 2)
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,2,104030195,45,'test:forge-optimistic')`, nil},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?, 'seed' FROM items WHERE character_id=2 AND origin='test:forge-optimistic'`, []any{initial}},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,71,3326,500)`, nil},
	)
	ctx := context.Background()
	items, err := store.Items(ctx, 2)
	if err != nil {
		t.Fatal(err)
	}
	target, ok := findSlotItem(items, 0, 2)
	if !ok || target.ID <= 0 {
		t.Fatal("seeded target missing")
	}
	req := buildForgePlain(0, 2, 104030195, 71, 0, 0)
	h := sha256.Sum256(req)
	resp, err := gamewire.EncodeForgeSuccess(gamewire.ForgeResultInput{MaterialSlot: 71, Remaining: 469, Before: 2, After: 3, Won: true, Space: 0, Slot: 2})
	if err != nil {
		t.Fatal(err)
	}
	// 1) Target state mismatch: DB says +2, commit believes baseline +3.
	wrongState := append([]byte(nil), initial...)
	wrongState[87] = 3
	_, err = store.CommitUpgradeTicketOnce(ctx, characters.UpgradeTicketCommit{
		CharacterID: 2, OperationKey: "forge:test:optimistic-state", RequestHash: h[:], Response: resp,
		TargetItemID: target.ID, TargetTemplate: target.Template, TargetSpace: 0, TargetSlot: 2,
		TargetBefore: wrongState, TargetAfter: initial,
		Stackables: []characters.StackableDelta{{Slot: 71, Template: 3326, Before: 500, After: 469}},
	})
	if err == nil || !strings.Contains(strings.ToLower(err.Error()), "state") {
		t.Fatalf("target optimistic mismatch error = %v", err)
	}
	// 2) Material snapshot mismatch: DB says 500, commit believes 499.
	_, err = store.CommitUpgradeTicketOnce(ctx, characters.UpgradeTicketCommit{
		CharacterID: 2, OperationKey: "forge:test:optimistic-mat", RequestHash: h[:], Response: resp,
		TargetItemID: target.ID, TargetTemplate: target.Template, TargetSpace: 0, TargetSlot: 2,
		TargetBefore: initial, TargetAfter: func() []byte { s := append([]byte(nil), initial...); s[87] = 3; return s }(),
		Stackables: []characters.StackableDelta{{Slot: 71, Template: 3326, Before: 499, After: 469}},
	})
	if err == nil {
		t.Fatal("material optimistic mismatch accepted")
	}
	if lv, state, ok := readForgeTargetLevel(t, store, 0, 2); !ok || lv != 2 || !bytes.Equal(state, initial) {
		t.Fatalf("rollback failed target level=%d ok=%v", lv, ok)
	}
	if got, ok := readForgeMaterial(t, store, 71); !ok || got != 500 {
		t.Fatalf("rollback failed material=%d ok=%v", got, ok)
	}
	items, _ = store.Items(ctx, 2)
	if _, ok := findSlotItem(items, 0, 71); !ok {
		t.Fatal("rollback removed stackable row")
	}
	if _, hit, err := store.LookupItemUseReplay(ctx, 2, "forge:test:optimistic-state", h[:]); err != nil || hit {
		t.Fatalf("rollback wrote replay row: hit=%v err=%v", hit, err)
	}
}

func TestParseForge430RealCapturedRequests(t *testing.T) {
	cases := []struct {
		name         string
		bodyHex      string
		space        byte
		slot         int16
		materialSlot int16
		mode         byte
	}{
		{"request-58 portable", "030c00df62e7175d000e000000beabd0c4d6c6d7f7b5c4b9e2bda30000000000", 3, 12, 93, 0},
		{"request-86 fixed", "030c00df62e7175f000e000000beabd0c4d6c6d7f7b5c4b9e2bda30000000000", 3, 12, 95, 0},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			plain, err := hex.DecodeString(tc.bodyHex)
			if err != nil || len(plain) != 32 {
				t.Fatalf("captured body decode len=%d err=%v", len(plain), err)
			}
			req, err := parseForge430(plain)
			if err != nil {
				t.Fatalf("parseForge430: %v", err)
			}
			want := forge430Request{Space: tc.space, Slot: tc.slot, Item: 401040095, MaterialSlot: tc.materialSlot, NameExtent: 14, Mode: tc.mode, MaterialSpace: 0}
			if req != want {
				t.Fatalf("request=%+v want %+v", req, want)
			}
			decoded, err := simplifiedchinese.GBK.NewDecoder().Bytes(plain[13 : 13+req.NameExtent])
			if err != nil || string(decoded) != "精心制作的光剑" {
				t.Fatalf("name bytes=%x decoded=%q err=%v", plain[13:13+req.NameExtent], string(decoded), err)
			}
		})
	}

	cat := testForgeMainCatalog(t)
	portableScript, err := cat.StackableScript(490026597)
	if err != nil {
		t.Fatalf("stackable script 490026597: %v", err)
	}
	if !catalog.ForgeIsPortable(portableScript) || catalog.ForgeHasFixedTicket(portableScript) {
		t.Fatal("material 490026597 must be classified portable, not fixed")
	}
	fixedScript, err := cat.StackableScript(490006074)
	if err != nil {
		t.Fatalf("stackable script 490006074: %v", err)
	}
	if !catalog.ForgeHasFixedTicket(fixedScript) {
		t.Fatal("material 490006074 must be classified as a fixed forging ticket")
	}
}

func TestParseForge430CapturedEventBodies(t *testing.T) {
	cases := []struct {
		name         string
		bodyHex      string
		space        byte
		slot         int16
		materialSlot int16
		nameExtent   int32
		wantName     string
	}{
		{"seq69 portable", "030c00df62e7175d000e000000beabd0c4d6c6d7f7b5c4b9e2bda30000000000", 3, 12, 93, 14, "精心制作的光剑"},
		{"seq162 normal", "030c00df62e7177b001200000028312920beabd0c4d6c6d7f7b5c4b9e2bda30000000000", 3, 12, 123, 18, "(1) 精心制作的光剑"},
		{"seq166 fixed bag", "000c00df62e7175f001200000028322920beabd0c4d6c6d7f7b5c4b9e2bda30000000000", 0, 12, 95, 18, "(2) 精心制作的光剑"},
		{"seq167 fixed bag", "000c00df62e7175e001200000028372920beabd0c4d6c6d7f7b5c4b9e2bda30000000000", 0, 12, 94, 18, "(7) 精心制作的光剑"},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			plain, err := hex.DecodeString(tc.bodyHex)
			if err != nil {
				t.Fatal(err)
			}
			req, err := parseForge430(plain)
			if err != nil {
				t.Fatalf("parseForge430: %v", err)
			}
			want := forge430Request{Space: tc.space, Slot: tc.slot, Item: 401040095, MaterialSlot: tc.materialSlot, NameExtent: tc.nameExtent, Mode: 0, MaterialSpace: 0}
			if req != want {
				t.Fatalf("request=%+v want %+v", req, want)
			}
			decoded, err := simplifiedchinese.GBK.NewDecoder().Bytes(plain[13 : 13+req.NameExtent])
			if err != nil || string(decoded) != tc.wantName {
				t.Fatalf("name=%q want %q err=%v", string(decoded), tc.wantName, err)
			}
		})
	}
}

func TestForgeSuccessRefreshFramesCoversBagAndWornTargets(t *testing.T) {
	stubWornClassifiers(t)
	const roleID int64 = 10
	const xp uint64 = 12345
	role := characters.Role{ID: roleID, Name: "LocalTest", Profession: 0, Growth: 0, Level: 1, Mode: 0}
	trees := [2][]gamewire.Skill{
		{{ID: 169, Level: 1, Slot: 0}},
		{{ID: 46, Level: 1, Slot: 1}},
	}
	entry, err := gamewire.UserInfoAddition565(uint16(roleID), map[string]float32{"[hp max]": 520, "[mp max]": 480}, trees)
	if err != nil {
		t.Fatal(err)
	}
	wornSlots := []uint16{12, 14, 15, 16, 17, 18, 19, 20, 21}
	worn := make([]characters.Item, 0, len(wornSlots)+1)
	for _, slot := range wornSlots {
		worn = append(worn, characters.Item{Space: 3, Slot: slot, Template: 1000, Durability: 48})
	}
	bagWeapon := characters.Item{ID: 99, Space: 0, Slot: 12, Template: 401040095, Durability: 48}
	for _, tc := range []struct {
		name  string
		items []characters.Item
	}{
		{"space0 bag target", append(append([]characters.Item(nil), worn...), bagWeapon)},
		{"space3 worn target", worn},
	} {
		t.Run(tc.name, func(t *testing.T) {
			packets, err := forgeSuccessRefreshFrames(role, tc.items, entry, trees, xp)
			if err != nil {
				t.Fatalf("forgeSuccessRefreshFrames: %v", err)
			}
			if len(packets) != 3 {
				t.Fatalf("frames=%d want 3: %+v", len(packets), packets)
			}
			if packets[0].Name != "actor_basic565_appearance_refreshed" || packets[0].Kind != 0 || packets[0].ID != 2 ||
				len(packets[0].Body) != 1200 {
				t.Fatalf("appearance frame=%s kind=%d id=%d len=%d, want actor_basic565 0/2 1200B",
					packets[0].Name, packets[0].Kind, packets[0].ID, len(packets[0].Body))
			}
			if !gamewire.IsEntry565ActorBasic(packets[0].Body) {
				t.Fatal("appearance frame is not actor_basic565")
			}
			if packets[1].Name != "avatar_body_refreshed" || packets[1].Kind != 0 || packets[1].ID != 2 ||
				!gamewire.IsEntry565ActorDetail(packets[1].Body) {
				t.Fatalf("detail frame=%s kind=%d id=%d len=%d", packets[1].Name, packets[1].Kind, packets[1].ID, len(packets[1].Body))
			}
			if binary.LittleEndian.Uint64(packets[1].Body[259:267]) != xp {
				t.Fatalf("detail frame xp=%d want %d", binary.LittleEndian.Uint64(packets[1].Body[259:267]), xp)
			}
			if packets[2].Name != "avatar_worn_registered" || packets[2].Kind != 0 || packets[2].ID != 14 {
				t.Fatalf("worn frame=%s kind=%d id=%d", packets[2].Name, packets[2].Kind, packets[2].ID)
			}
		})
	}
}
