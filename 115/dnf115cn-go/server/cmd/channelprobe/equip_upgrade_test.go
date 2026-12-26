package main

import (
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/binary"
	"fmt"
	"testing"

	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
)

func encodeEquipUpgradeRequest(first byte, space byte, slot uint16, mode uint32) []byte {
	out := make([]byte, 8)
	out[0] = first
	out[1] = space
	binary.LittleEndian.PutUint16(out[2:4], slot)
	binary.LittleEndian.PutUint32(out[4:8], mode)
	return out
}

func TestEquipUpgradeRequestAndResponseEncoding(t *testing.T) {
	for _, tc := range []struct {
		name string
		raw  []byte
		ok   bool
	}{
		{"bag", encodeEquipUpgradeRequest(0, 0, 13, 1), true},
		{"worn", encodeEquipUpgradeRequest(7, 3, 12, 2), true},
		{"short", []byte{0, 0, 13, 0, 1, 0, 0}, false},
		{"long", make([]byte, 9), false},
		{"space", encodeEquipUpgradeRequest(0, 1, 13, 1), false},
		{"negative-slot", encodeEquipUpgradeRequest(0, 0, 0x8000, 1), false},
		{"mode0", encodeEquipUpgradeRequest(0, 0, 13, 0), false},
		{"mode3", encodeEquipUpgradeRequest(0, 0, 13, 3), false},
	} {
		req, err := parseEquipUpgradeRequest(tc.raw)
		if (err == nil) != tc.ok {
			t.Fatalf("%s: err=%v want ok=%v", tc.name, err, tc.ok)
		}
		if err == nil {
			if req.Space != tc.raw[1] || req.Slot != binary.LittleEndian.Uint16(tc.raw[2:4]) || req.Mode != binary.LittleEndian.Uint32(tc.raw[4:8]) {
				t.Fatalf("%s: parsed %+v", tc.name, req)
			}
		}
	}
	ok := equipUpgradeSuccessPayload(13, 100051204)
	if len(ok) != 8 || ok[0] != 1 || ok[7] != 0 || binary.LittleEndian.Uint16(ok[1:3]) != 13 || binary.LittleEndian.Uint32(ok[3:7]) != 100051204 {
		t.Fatalf("success payload = %x", ok)
	}
	bad := equipUpgradeFailurePayload(17)
	if len(bad) != 8 || bad[0] != 0 || binary.LittleEndian.Uint16(bad[1:3]) != 17 || !bytes.Equal(bad[3:], make([]byte, 5)) {
		t.Fatalf("failure payload = %x", bad)
	}
}

type fakeEquipUpgradeStore struct {
	items         []characters.Item
	gold          uint32
	replayHit     bool
	replayHash    []byte
	replayResp    []byte
	lookupErr     error
	commitErr     error
	commitReplays bool
	commitCalls   int
	lastCommit    characters.EquipmentUpgradeCommit
	itemsCalls    int
}

func (f *fakeEquipUpgradeStore) Items(ctx context.Context, role int64) ([]characters.Item, error) {
	f.itemsCalls++
	return append([]characters.Item(nil), f.items...), nil
}

func (f *fakeEquipUpgradeStore) Gold(ctx context.Context, role int64) (uint32, error) {
	return f.gold, nil
}

func (f *fakeEquipUpgradeStore) LookupItemUseReplay(ctx context.Context, roleID int64, operationKey string, requestHash []byte) ([]byte, bool, error) {
	if f.lookupErr != nil {
		return nil, false, f.lookupErr
	}
	if !f.replayHit {
		return nil, false, nil
	}
	if len(f.replayHash) == len(requestHash) && !bytes.Equal(f.replayHash, requestHash) {
		return nil, false, fmt.Errorf("item use replay hash mismatch")
	}
	return append([]byte(nil), f.replayResp...), true, nil
}

func (f *fakeEquipUpgradeStore) CommitEquipmentUpgradeOnce(ctx context.Context, c characters.EquipmentUpgradeCommit) (characters.EquipmentUpgradeResult, error) {
	f.commitCalls++
	f.lastCommit = c
	if f.commitErr != nil {
		return characters.EquipmentUpgradeResult{}, f.commitErr
	}
	if f.commitReplays {
		return characters.EquipmentUpgradeResult{Replayed: true, Response: append([]byte(nil), c.Response...)}, nil
	}
	return characters.EquipmentUpgradeResult{Response: append([]byte(nil), c.Response...)}, nil
}

type fakeEquipUpgradeCatalog struct {
	groups    map[uint32]catalog.EquipmentUpgradeGroup
	equipment map[uint32]catalog.EquipmentUpgradeEquipment
	stackable map[uint32]string
	levels    map[int32][]catalog.OptionLevelThreshold
}

func (f *fakeEquipUpgradeCatalog) Group(mode uint32) (catalog.EquipmentUpgradeGroup, bool) {
	g, ok := f.groups[mode]
	return g, ok
}

func (f *fakeEquipUpgradeCatalog) OptionLevel(minLevel int32, experience uint64) int32 {
	key := int32(0)
	if minLevel == 110 {
		key = 110
	}
	level := int32(0)
	for _, th := range f.levels[key] {
		if th.Experience <= experience {
			level = th.Level
		} else {
			break
		}
	}
	return level
}

func (f *fakeEquipUpgradeCatalog) Equipment(item uint32) (catalog.EquipmentUpgradeEquipment, bool) {
	e, ok := f.equipment[item]
	return e, ok
}

func (f *fakeEquipUpgradeCatalog) StackableKind(item uint32) (string, bool) {
	k, ok := f.stackable[item]
	return k, ok
}

func newFakeEquipUpgradeCatalog() *fakeEquipUpgradeCatalog {
	return &fakeEquipUpgradeCatalog{
		groups: map[uint32]catalog.EquipmentUpgradeGroup{
			1: {
				Mode: 1, Upgrades: map[uint32]uint32{100051198: 100051204},
				Costs: []catalog.EquipmentUpgradeCost{{Item: 10327283, Count: 300}, {Item: 0, Count: 200000}},
			},
			2: {
				Mode:                2,
				Upgrades:            map[uint32]uint32{100090732: 100081088, 404030142: 104030919, 401040140: 101040843},
				Costs:               []catalog.EquipmentUpgradeCost{{Item: 10361514, Count: 1}},
				RequiredOptionLevel: 80,
			},
		},
		equipment: map[uint32]catalog.EquipmentUpgradeEquipment{
			100051198: {Rule: catalog.EquipmentRule{Template: 100051198, Type: "[coat]", MinimumLevel: 105}, Jobs: []string{"[all]"}},
			100051204: {Rule: catalog.EquipmentRule{Template: 100051204, Type: "[coat]", MinimumLevel: 110}, Jobs: []string{"[all]"}},
			100090732: {Rule: catalog.EquipmentRule{Template: 100090732, Type: "[coat]", MinimumLevel: 105}, Jobs: []string{"[all]"}},
			100081088: {Rule: catalog.EquipmentRule{Template: 100081088, Type: "[coat]", MinimumLevel: 115}, Jobs: []string{"[all]"}},
			404030142: {Rule: catalog.EquipmentRule{Template: 404030142, Type: "[weapon]", MinimumLevel: 110}, Jobs: []string{"[gunner]"}, IsNotNewRandomOption: true},
			104030919: {Rule: catalog.EquipmentRule{Template: 104030919, Type: "[weapon]", MinimumLevel: 110}, Jobs: []string{"[gunner]"}, IsNotNewRandomOption: true},
			401040140: {Rule: catalog.EquipmentRule{Template: 401040140, Type: "[weapon]", MinimumLevel: 110}, Jobs: []string{"[swordman]"}},
			101040843: {Rule: catalog.EquipmentRule{Template: 101040843, Type: "[weapon]", MinimumLevel: 110}, Jobs: []string{"[swordman]"}},
		},
		stackable: map[uint32]string{10327283: "[material]", 10361514: "[material]"},
		levels: map[int32][]catalog.OptionLevelThreshold{
			0:   {{Level: 79, Experience: 2000000}, {Level: 80, Experience: 2808799}},
			110: {{Level: 79, Experience: 800000000}, {Level: 80, Experience: 849380758}},
		},
	}
}

func fakeEquipState(slot uint16, template uint32, durability uint16, exp uint64) []byte {
	state := make([]byte, 212)
	binary.LittleEndian.PutUint16(state[0:2], slot)
	binary.LittleEndian.PutUint32(state[2:6], template)
	binary.LittleEndian.PutUint16(state[11:13], durability)
	binary.LittleEndian.PutUint64(state[167:175], exp)
	return state
}

func fakeEquipStateWithOptionLevels(slot uint16, template uint32, durability uint16, exp uint64, levels [4]byte) []byte {
	state := fakeEquipState(slot, template, durability, exp)
	copy(state[162:166], levels[:])
	return state
}

func TestEquipUpgrade2135Mode1SuccessCrossStackAndReplay(t *testing.T) {
	cat := newFakeEquipUpgradeCatalog()
	store := &fakeEquipUpgradeStore{
		items: []characters.Item{
			{ID: 501, Space: 0, Slot: 13, Template: 100051198, Durability: 60},
			{ID: 0, Space: 0, Slot: 65, Template: 10327283, Quantity: 200},
			{ID: 0, Space: 0, Slot: 66, Template: 10327283, Quantity: 500},
		},
		gold: 1000000,
	}
	engine := &equipUpgradeEngine{catalog: cat, store: store}
	role := characters.Role{ID: 2, Profession: 0, Level: 115}
	plain := encodeEquipUpgradeRequest(0, 0, 13, 1)
	out := engine.process(context.Background(), role, 42, plain)
	if out.Status != "ok" || !out.Committed || out.Replayed || out.Error != "" {
		t.Fatalf("outcome=%+v", out)
	}
	if !bytes.Equal(out.Response, equipUpgradeSuccessPayload(13, 100051204)) {
		t.Fatalf("response=%x", out.Response)
	}
	if out.Mode != 1 || out.Space != 0 || out.Slot != 13 || out.TargetItemID != 501 || out.SourceItem != 100051198 || out.ResultItem != 100051204 || out.Worn {
		t.Fatalf("identity fields=%+v", out)
	}
	if out.GoldBefore != 1000000 || out.GoldCost != 200000 || out.GoldAfter != 800000 {
		t.Fatalf("gold fields=%+v", out)
	}
	if len(out.Materials) != 2 || out.Materials[0] != (characters.StackableDelta{Slot: 65, Template: 10327283, Before: 200, After: 0}) ||
		out.Materials[1] != (characters.StackableDelta{Slot: 66, Template: 10327283, Before: 500, After: 400}) {
		t.Fatalf("materials=%+v", out.Materials)
	}
	hash := sha256.Sum256(plain)
	if out.HashHex != fmt.Sprintf("%x", hash[:]) || out.Key != fmt.Sprintf("equipment-upgrade:2:42:%x", hash[:8]) {
		t.Fatalf("key=%s hash=%s", out.Key, out.HashHex)
	}
	if store.commitCalls != 1 {
		t.Fatalf("commit calls=%d", store.commitCalls)
	}
	c := store.lastCommit
	if c.CharacterID != 2 || c.TargetItemID != 501 || c.TargetTemplate != 100051198 || c.ResultTemplate != 100051204 ||
		c.TargetSpace != 0 || c.TargetSlot != 13 || c.GoldBefore != 1000000 || c.GoldCost != 200000 || !bytes.Equal(c.RequestHash, hash[:]) {
		t.Fatalf("commit=%+v", c)
	}
	if len(c.TargetBefore) != 212 || len(c.TargetAfter) != 212 || binary.LittleEndian.Uint32(c.TargetBefore[2:6]) != 100051198 ||
		binary.LittleEndian.Uint32(c.TargetAfter[2:6]) != 100051204 || !bytes.Equal(c.TargetBefore[:2], c.TargetAfter[:2]) ||
		!bytes.Equal(c.TargetBefore[6:], c.TargetAfter[6:]) {
		t.Fatalf("commit state before=%x after=%x", c.TargetBefore, c.TargetAfter)
	}
	if !bytes.Equal(out.StateBefore, c.TargetBefore) || !bytes.Equal(out.StateAfter, c.TargetAfter) {
		t.Fatalf("outcome state differs from commit")
	}

	// Replay hit returns the cached 8-byte success without a new commit.
	store.replayHit = true
	store.replayHash = hash[:]
	store.replayResp = append([]byte(nil), out.Response...)
	replay := engine.process(context.Background(), role, 42, plain)
	if replay.Status != "replay" || !replay.Replayed || replay.Committed || !bytes.Equal(replay.Response, out.Response) {
		t.Fatalf("replay=%+v", replay)
	}
	if store.commitCalls != 1 {
		t.Fatalf("replay called commit: %d", store.commitCalls)
	}
	store.lookupErr = fmt.Errorf("item use replay hash mismatch")
	conflict := engine.process(context.Background(), role, 42, plain)
	if conflict.Status != "rejected" || conflict.ErrorCode != 19 || conflict.Response[0] != 0 || binary.LittleEndian.Uint16(conflict.Response[1:3]) != 19 {
		t.Fatalf("conflict=%+v", conflict)
	}
	if store.commitCalls != 1 {
		t.Fatalf("conflict called commit: %d", store.commitCalls)
	}
}

func TestEquipUpgrade2135MaterialAndGoldShortage(t *testing.T) {
	cat := newFakeEquipUpgradeCatalog()
	role := characters.Role{ID: 2}
	plain := encodeEquipUpgradeRequest(0, 0, 13, 1)
	baseItems := []characters.Item{
		{ID: 501, Space: 0, Slot: 13, Template: 100051198, Durability: 60},
		{ID: 0, Space: 0, Slot: 65, Template: 10327283, Quantity: 299},
	}
	for _, tc := range []struct {
		name   string
		items  []characters.Item
		gold   uint32
		kind   string
		reason string
	}{
		{"stack shortage", baseItems, 1000000, "[material]", "insufficient material 10327283"},
		{"gold shortage", []characters.Item{baseItems[0], {ID: 0, Space: 0, Slot: 65, Template: 10327283, Quantity: 300}}, 100, "[material]", "insufficient gold"},
		{"not material", []characters.Item{baseItems[0], {ID: 0, Space: 0, Slot: 65, Template: 10327283, Quantity: 300}}, 1000000, "[consumable]", "not material"},
		{"missing definition", []characters.Item{baseItems[0], {ID: 0, Space: 0, Slot: 65, Template: 10327283, Quantity: 300}}, 1000000, "", "definition missing"},
	} {
		catCopy := *cat
		catCopy.stackable = map[uint32]string{10327283: "[material]", 10361514: "[material]"}
		if tc.kind == "" {
			delete(catCopy.stackable, 10327283)
		} else if tc.kind != "[material]" {
			catCopy.stackable[10327283] = tc.kind
		}
		store := &fakeEquipUpgradeStore{items: tc.items, gold: tc.gold}
		out := (&equipUpgradeEngine{catalog: &catCopy, store: store}).process(context.Background(), role, 1, plain)
		if out.Status != "material_shortage" || out.ErrorCode != 17 || out.Response[0] != 0 || binary.LittleEndian.Uint16(out.Response[1:3]) != 17 {
			t.Fatalf("%s: outcome=%+v", tc.name, out)
		}
		if store.commitCalls != 0 {
			t.Fatalf("%s: commit called", tc.name)
		}
		if out.Error == "" || !bytes.Contains([]byte(out.Error), []byte(tc.reason)) {
			t.Fatalf("%s: error=%q want contains %q", tc.name, out.Error, tc.reason)
		}
	}
}

func TestEquipUpgrade2135RejectsInvalidTargetsAndSlots(t *testing.T) {
	cat := newFakeEquipUpgradeCatalog()
	role := characters.Role{ID: 2, Level: 115}
	engineFor := func(items []characters.Item) (*equipUpgradeEngine, *fakeEquipUpgradeStore) {
		store := &fakeEquipUpgradeStore{items: items, gold: 1000000}
		return &equipUpgradeEngine{catalog: cat, store: store}, store
	}
	// Parse errors do not read the store at all.
	store0 := &fakeEquipUpgradeStore{}
	out0 := (&equipUpgradeEngine{catalog: cat, store: store0}).process(context.Background(), role, 1, []byte{0, 0, 13, 0, 1, 0, 0})
	if out0.Status != "rejected" || out0.ErrorCode != 19 || store0.itemsCalls != 0 || store0.commitCalls != 0 {
		t.Fatalf("short request=%+v itemsCalls=%d", out0, store0.itemsCalls)
	}
	// Missing target.
	eng, st := engineFor([]characters.Item{{ID: 501, Space: 3, Slot: 13, Template: 100051198, Durability: 60}})
	if out := eng.process(context.Background(), role, 1, encodeEquipUpgradeRequest(0, 0, 13, 1)); out.Status != "rejected" || out.ErrorCode != 19 || st.commitCalls != 0 {
		t.Fatalf("missing target=%+v", out)
	}
	// Bag slots 0..8 cannot be upgrade targets.
	eng, st = engineFor([]characters.Item{{ID: 501, Space: 0, Slot: 8, Template: 100051198, Durability: 60}})
	if out := eng.process(context.Background(), role, 1, encodeEquipUpgradeRequest(0, 0, 8, 1)); out.Status != "rejected" || out.ErrorCode != 19 || st.commitCalls != 0 {
		t.Fatalf("slot8=%+v", out)
	}
	// Template not in upgrade list.
	eng, st = engineFor([]characters.Item{{ID: 501, Space: 0, Slot: 13, Template: 404030142, Durability: 60}})
	if out := eng.process(context.Background(), role, 1, encodeEquipUpgradeRequest(0, 0, 13, 1)); out.Status != "rejected" || out.ErrorCode != 19 || st.commitCalls != 0 {
		t.Fatalf("not in list=%+v", out)
	}
	// Existing state template mismatch.
	badState := fakeEquipState(13, 100061081, 60, 0)
	eng, st = engineFor([]characters.Item{{ID: 501, Space: 0, Slot: 13, Template: 100051198, Durability: 60, State: badState}})
	if out := eng.process(context.Background(), role, 1, encodeEquipUpgradeRequest(0, 0, 13, 1)); out.Status != "rejected" || out.ErrorCode != 19 || st.commitCalls != 0 {
		t.Fatalf("state template mismatch=%+v", out)
	}
	// Required experience gate on mode 1.
	gateCat := *cat
	g1 := cat.groups[1]
	g1.RequiredExperience = 100000
	gateCat.groups = map[uint32]catalog.EquipmentUpgradeGroup{1: g1, 2: cat.groups[2]}
	eng = &equipUpgradeEngine{catalog: &gateCat, store: &fakeEquipUpgradeStore{items: []characters.Item{{ID: 501, Space: 0, Slot: 13, Template: 100051198, Durability: 60}}, gold: 1000000}}
	if out := eng.process(context.Background(), role, 1, encodeEquipUpgradeRequest(0, 0, 13, 1)); out.Status != "rejected" || out.ErrorCode != 19 || !bytes.Contains([]byte(out.Error), []byte("experience")) {
		t.Fatalf("experience gate=%+v", out)
	}
	// Commit error maps to generic 19 and a failure response.
	eng, st = engineFor([]characters.Item{{ID: 501, Space: 0, Slot: 13, Template: 100051198, Durability: 60}, {ID: 0, Space: 0, Slot: 65, Template: 10327283, Quantity: 300}})
	st.commitErr = fmt.Errorf("disk full")
	out := eng.process(context.Background(), role, 1, encodeEquipUpgradeRequest(0, 0, 13, 1))
	if out.Status != "failed" || out.ErrorCode != 19 || out.Response[0] != 0 || binary.LittleEndian.Uint16(out.Response[1:3]) != 19 || out.Materials != nil {
		t.Fatalf("commit error=%+v", out)
	}
}

func TestEquipUpgrade2135Mode2OptionLevelsAndWeaponBypass(t *testing.T) {
	cat := newFakeEquipUpgradeCatalog()
	role := characters.Role{ID: 2, Level: 115}
	plainMode2 := func(slot uint16) []byte { return encodeEquipUpgradeRequest(0, 0, slot, 2) }
	stack := characters.Item{ID: 0, Space: 0, Slot: 65, Template: 10361514, Quantity: 1}

	// 领域之主防具: all four option levels must be 80. High growth exp alone
	// is no longer sufficient (stage7's exp-curve shortcut was wrong).
	armorBelow := fakeEquipStateWithOptionLevels(21, 100090732, 60, 2808799, [4]byte{80, 79, 80, 80})
	itemsBelow := []characters.Item{
		{ID: 601, Space: 0, Slot: 21, Template: 100090732, Durability: 60, State: armorBelow},
		stack,
	}
	st := &fakeEquipUpgradeStore{items: itemsBelow, gold: 0}
	out := (&equipUpgradeEngine{catalog: cat, store: st}).process(context.Background(), role, 1, plainMode2(21))
	if out.Status != "rejected" || out.ErrorCode != 19 || !bytes.Contains([]byte(out.Error), []byte("domain lord option 2 level 79 below required 80")) || st.commitCalls != 0 {
		t.Fatalf("armor below level=%+v", out)
	}

	armorExpOnly := fakeEquipStateWithOptionLevels(21, 100090732, 60, 3000000, [4]byte{0, 0, 0, 0})
	itemsExpOnly := []characters.Item{
		{ID: 601, Space: 0, Slot: 21, Template: 100090732, Durability: 60, State: armorExpOnly},
		stack,
	}
	st = &fakeEquipUpgradeStore{items: itemsExpOnly, gold: 0}
	out = (&equipUpgradeEngine{catalog: cat, store: st}).process(context.Background(), role, 1, plainMode2(21))
	if out.Status != "rejected" || out.ErrorCode != 19 || !bytes.Contains([]byte(out.Error), []byte("domain lord option 1 level 0 below required 80")) || st.commitCalls != 0 {
		t.Fatalf("armor high exp zero levels=%+v", out)
	}

	// At 80/80/80/80 -> success; option ids, levels, transfer mask and growth
	// exp [154:175] are cleared because the result removes attributes 1~4.
	armorAt := fakeEquipStateWithOptionLevels(21, 100090732, 60, 2808799, [4]byte{80, 80, 80, 80})
	binary.LittleEndian.PutUint16(armorAt[154:156], 101)
	armorAt[166] = 1
	itemsAt := []characters.Item{
		{ID: 601, Space: 0, Slot: 21, Template: 100090732, Durability: 60, State: armorAt},
		stack,
	}
	st = &fakeEquipUpgradeStore{items: itemsAt, gold: 0}
	out = (&equipUpgradeEngine{catalog: cat, store: st}).process(context.Background(), role, 1, plainMode2(21))
	if out.Status != "ok" || !out.Committed || out.ResultItem != 100081088 || !out.ClearedRandomOptions {
		t.Fatalf("armor at threshold=%+v", out)
	}
	if !bytes.Equal(out.StateBefore[154:175], armorAt[154:175]) {
		t.Fatalf("state before option region changed: %x", out.StateBefore[154:175])
	}
	if !bytes.Equal(out.StateAfter[154:175], make([]byte, 21)) {
		t.Fatalf("state after option region not cleared: %x", out.StateAfter[154:175])
	}
	if binary.LittleEndian.Uint32(out.StateAfter[2:6]) != 100081088 {
		t.Fatalf("state after template=%d", binary.LittleEndian.Uint32(out.StateAfter[2:6]))
	}
	if !st.lastCommit.ClearRandomOptions {
		t.Fatalf("armor commit ClearRandomOptions=false")
	}
	if len(st.lastCommit.Stackables) != 1 || st.lastCommit.Stackables[0] != (characters.StackableDelta{Slot: 65, Template: 10361514, Before: 1, After: 0}) || st.lastCommit.GoldCost != 0 {
		t.Fatalf("mode2 commit=%+v", st.lastCommit)
	}

	// Mode2 weapons in the table are final 太初 templates: exp 0 / option
	// levels 0 must pass, both with and without [is not NewRandomOption].
	weaponCases := []struct {
		name   string
		slot   uint16
		source uint32
		result uint32
	}{
		{"weapon notNew", 22, 404030142, 104030919},
		{"weapon 401040140 no notNew", 23, 401040140, 101040843},
	}
	for _, tc := range weaponCases {
		state := fakeEquipState(tc.slot, tc.source, 48, 0)
		binary.LittleEndian.PutUint16(state[154:156], 55)
		weaponItems := []characters.Item{
			{ID: 602, Space: 0, Slot: tc.slot, Template: tc.source, Durability: 48, State: state},
			stack,
		}
		st = &fakeEquipUpgradeStore{items: weaponItems, gold: 0}
		out = (&equipUpgradeEngine{catalog: cat, store: st}).process(context.Background(), role, 1, plainMode2(tc.slot))
		if out.Status != "ok" || !out.Committed || out.ResultItem != tc.result || out.ClearedRandomOptions {
			t.Fatalf("%s=%+v", tc.name, out)
		}
		if !bytes.Equal(out.StateBefore[154:175], out.StateAfter[154:175]) || !bytes.Equal(out.StateBefore[6:154], out.StateAfter[6:154]) {
			t.Fatalf("%s changed non-template state", tc.name)
		}
		if st.lastCommit.ClearRandomOptions {
			t.Fatalf("%s commit ClearRandomOptions=true", tc.name)
		}
	}
}

func TestEquipUpgrade2135WornPlacementChecks(t *testing.T) {
	cat := newFakeEquipUpgradeCatalog()
	cat.groups[2] = catalog.EquipmentUpgradeGroup{
		Mode: 2, Upgrades: map[uint32]uint32{404040001: 404040002}, Costs: []catalog.EquipmentUpgradeCost{{Item: 10361514, Count: 1}},
	}
	cat.equipment[404040001] = catalog.EquipmentUpgradeEquipment{Rule: catalog.EquipmentRule{Template: 404040001, Type: "[weapon]", MinimumLevel: 105}, Jobs: []string{"[swordman]", "[at swordman]"}}
	cat.equipment[404040002] = catalog.EquipmentUpgradeEquipment{Rule: catalog.EquipmentRule{Template: 404040002, Type: "[weapon]", MinimumLevel: 110}, Jobs: []string{"[swordman]"}}
	stack := characters.Item{ID: 0, Space: 0, Slot: 65, Template: 10361514, Quantity: 1}
	plain := encodeEquipUpgradeRequest(0, 3, 12, 2)
	target := characters.Item{ID: 701, Space: 3, Slot: 12, Template: 404040001, Durability: 48}
	run := func(role characters.Role, items []characters.Item) (equipUpgradeOutcome, *fakeEquipUpgradeStore) {
		st := &fakeEquipUpgradeStore{items: items, gold: 0}
		return (&equipUpgradeEngine{catalog: cat, store: st}).process(context.Background(), role, 1, plain), st
	}
	if out, st := run(characters.Role{ID: 2, Profession: 0, Level: 115}, []characters.Item{target, stack}); out.Status != "ok" || !out.Worn || !out.Committed || st.commitCalls != 1 {
		t.Fatalf("worn ok=%+v", out)
	}
	if out, st := run(characters.Role{ID: 2, Profession: 0, Level: 109}, []characters.Item{target, stack}); out.Status != "rejected" || out.ErrorCode != 19 || st.commitCalls != 0 {
		t.Fatalf("worn low level=%+v", out)
	}
	if out, st := run(characters.Role{ID: 2, Profession: 2, Level: 115}, []characters.Item{target, stack}); out.Status != "rejected" || out.ErrorCode != 19 || st.commitCalls != 0 {
		t.Fatalf("worn wrong job=%+v", out)
	}
	wrongSlotTarget := target
	wrongSlotTarget.Slot = 14
	wrongSlotPlain := encodeEquipUpgradeRequest(0, 3, 14, 2)
	st := &fakeEquipUpgradeStore{items: []characters.Item{wrongSlotTarget, stack}, gold: 0}
	out := (&equipUpgradeEngine{catalog: cat, store: st}).process(context.Background(), characters.Role{ID: 2, Profession: 0, Level: 115}, 1, wrongSlotPlain)
	if out.Status != "rejected" || out.ErrorCode != 19 || st.commitCalls != 0 {
		t.Fatalf("worn slot type=%+v", out)
	}
}
