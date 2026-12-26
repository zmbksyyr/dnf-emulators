package main

import (
	"bytes"
	"context"
	"encoding/binary"
	"fmt"
	"strings"
	"testing"

	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
)

func TestPaidUpgradeQuoteGoldFormula(t *testing.T) {
	cat := testUpgradeTicketCatalog(t)
	coat, err := cat.EquipmentRule(100050240)
	if err != nil {
		t.Fatal(err)
	}
	if coat.Type != "[coat]" || coat.Rarity != 2 || coat.MinimumLevel != 80 {
		t.Fatalf("coat rule = %+v", coat)
	}
	q, err := cat.RequirePaid(catalog.UpgradeModeReinforce, 4, coat, true, false, 0)
	if err != nil {
		t.Fatal(err)
	}
	if q.Material != 3037 || q.Count != 50 || q.Gold != 70493 || q.Outcome.Penalty != 1 || q.Outcome.FailureWeight != 20000 {
		t.Fatalf("normal coat +4 quote = %+v", q)
	}
	weapon, err := cat.EquipmentRule(101040030)
	if err != nil {
		t.Fatal(err)
	}
	q, err = cat.RequirePaid(catalog.UpgradeModeReinforce, 0, weapon, true, false, 0)
	if err != nil {
		t.Fatal(err)
	}
	if q.Material != 3037 || q.Count != 10 || q.Gold != 21148 || q.Outcome.FailureWeight != 0 {
		t.Fatalf("normal weapon +0 quote = %+v", q)
	}
	high, err := cat.EquipmentRule(100050920)
	if err != nil {
		t.Fatal(err)
	}
	if high.MinimumLevel != 100 || high.Rarity != 4 {
		t.Fatalf("high rule = %+v", high)
	}
	q, err = cat.RequirePaid(catalog.UpgradeModeReinforce, 4, high, true, false, 0)
	if err != nil {
		t.Fatal(err)
	}
	if q.Material != 3037 || q.Count != 50 || q.Gold != 295500 || q.Outcome.FailureWeight != 20000 {
		t.Fatalf("normal high-level quote = %+v", q)
	}
	q, err = cat.RequirePaid(catalog.UpgradeModeReinforce, 12, coat, true, false, 0)
	if err != nil {
		t.Fatal(err)
	}
	if q.Material != 3037 || q.Count != 160 || q.Outcome.Penalty != 3 {
		t.Fatalf("normal coat +12 quote = %+v", q)
	}
	for _, tc := range []struct {
		level byte
		count uint32
	}{{10, 11}, {11, 12}, {12, 13}} {
		q, err = cat.RequirePaid(catalog.UpgradeModeAmplify, tc.level, coat, true, false, 0)
		if err != nil {
			t.Fatal(err)
		}
		if q.Material != 3242 || q.Count != tc.count {
			t.Fatalf("amplify coat +%d quote = %+v", tc.level, q)
		}
	}
	if q, err = cat.RequirePaid(catalog.UpgradeModeAmplify, 4, coat, true, false, 0); err != nil || q.Material != 3242 || q.Count != 5 || q.Gold != 56700 || q.Outcome.Penalty != 2 || q.Outcome.Decrease != 1 || q.Outcome.FailureWeight != 20000 {
		t.Fatalf("amplify quote = %+v err=%v", q, err)
	}
	if !cat.IsPaidMaterial(catalog.UpgradeModeReinforce, 3037, false) || cat.IsPaidMaterial(catalog.UpgradeModeReinforce, 3242, false) {
		t.Fatal("normal paid material identity mismatch")
	}
	if !cat.IsPaidMaterial(catalog.UpgradeModeAmplify, 3242, false) || cat.IsPaidMaterial(catalog.UpgradeModeAmplify, 3037, false) {
		t.Fatal("amplify paid material identity mismatch")
	}

	safeWeapon, err := cat.EquipmentRule(101040582)
	if err != nil {
		t.Fatal(err)
	}
	if safeWeapon.Type != "[weapon]" || safeWeapon.MinimumLevel != 100 || safeWeapon.Rarity != 2 {
		t.Fatalf("safe weapon rule = %+v", safeWeapon)
	}
	safe, err := cat.RequirePaid(catalog.UpgradeModeReinforce, 0, safeWeapon, false, true, 0)
	if err != nil {
		t.Fatal(err)
	}
	if safe.Material != 10327281 || safe.AlternativeMaterial != 10327284 || safe.Count != 40 || safe.Gold != 124448 || safe.FailureIncrement != 1 || safe.Outcome.FailureWeight != 0 || safe.Outcome.Penalty != 1 {
		t.Fatalf("normal safe +0 quote = %+v", safe)
	}
	if !cat.IsPaidMaterial(catalog.UpgradeModeReinforce, 10327281, true) || !cat.IsPaidMaterial(catalog.UpgradeModeReinforce, 10327284, true) {
		t.Fatal("safe materials not recognized")
	}
	safeFail, err := cat.RequirePaid(catalog.UpgradeModeReinforce, 4, safeWeapon, false, true, 1)
	if err != nil {
		t.Fatal(err)
	}
	if safeFail.Material != 10327281 || safeFail.Count != 81 || safeFail.Gold != 247893 || safeFail.Outcome.FailureWeight != 15000 {
		t.Fatalf("normal safe +4 failures=1 quote = %+v", safeFail)
	}
	ampSafe, err := cat.RequirePaid(catalog.UpgradeModeAmplify, 4, high, false, true, 0)
	if err != nil {
		t.Fatal(err)
	}
	if ampSafe.Material != 10327282 || ampSafe.AlternativeMaterial != 10327285 || ampSafe.Outcome.Penalty != 1 || ampSafe.Count == 0 || ampSafe.FailureIncrement == 0 {
		t.Fatalf("amplify safe +4 quote = %+v", ampSafe)
	}
	if !cat.IsPaidMaterial(catalog.UpgradeModeAmplify, 10327282, true) || !cat.IsPaidMaterial(catalog.UpgradeModeAmplify, 10327285, true) {
		t.Fatal("amplify safe materials not recognized")
	}
	if _, err := cat.RequirePaid(catalog.UpgradeModeReinforce, 0, coat, false, true, 0); err == nil || !strings.Contains(err.Error(), "minimum level") {
		t.Fatalf("safe on level80 target err=%v", err)
	}
	if _, err := cat.RequirePaid(catalog.UpgradeModeAmplify, 0, weapon, true, false, 0); err == nil || !strings.Contains(err.Error(), "rarity") {
		t.Fatalf("amplify rarity1 target err=%v", err)
	}
}

func TestPaidUpgradeRejectsUnaffordableGold(t *testing.T) {
	cat := testUpgradeTicketCatalog(t)
	state := seedEquipmentState(20, 100050240, 60, 4, 0, 0)
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO wallets(character_id,gold) VALUES(2,70000)`, nil},
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,20,100050240,60,'test:paid-gold')`, nil},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?,'seed' FROM items WHERE character_id=2 AND origin='test:paid-gold'`, []any{state}},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,68,3037,100)`, nil},
	)
	plain := buildUpgradeTicketPlain(0, 0, 20, 100050240, 68, -1, 0, 0)
	out := processUpgradeTicket80(context.Background(), store, cat, 2, 85, "[fighter]", plain, 100, upgradeTicketTestNow(), func(max int) (int, error) { return 0, nil })
	if out.Committed || !out.Rejected || !out.Paid || len(out.Response) != 4 || !strings.Contains(out.Err, "Not enough gold") {
		t.Fatalf("unaffordable outcome = %+v", out)
	}
	gold, _ := store.Gold(context.Background(), 2)
	items, _ := store.Items(context.Background(), 2)
	material, _ := findSlotItem(items, 0, 68)
	target, _ := findSlotItem(items, 0, 20)
	growth, _ := gamewire.StoredItemRecord(target).Growth()
	if gold != 70000 || material.Quantity != 100 || growth.Reinforcement != 4 {
		t.Fatalf("unafter = gold %d material %+v growth %+v", gold, material, growth)
	}
}

func TestPaidUpgradeSafeFailureIncrementsCounter(t *testing.T) {
	cat := testUpgradeTicketCatalog(t)
	state := seedEquipmentState(20, 101040582, 60, 4, 0, 0)
	state[175] = 1
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO wallets(character_id,gold) VALUES(2,1000000)`, nil},
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,20,101040582,60,'test:paid-safe')`, nil},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?,'seed' FROM items WHERE character_id=2 AND origin='test:paid-safe'`, []any{state}},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,68,10327281,200)`, nil},
	)
	plain := buildUpgradeTicketPlain(0, 0, 20, 101040582, 68, -1, 0, 1)
	out := processUpgradeTicket80(context.Background(), store, cat, 2, 115, "[fighter]", plain, 101, upgradeTicketTestNow(), func(max int) (int, error) { return 99999, nil })
	if !out.Committed || out.Won || !out.Safe || out.OutputFailureResult != 1 || out.NewLevel != 4 || out.Chance != 85000 || out.FailureCounterBefore != 1 || out.FailureCounterAfter != 2 || out.Remaining != 119 || out.GoldCost != 247893 {
		t.Fatalf("safe failure outcome = %+v", out)
	}
	gold, _ := store.Gold(context.Background(), 2)
	if gold != 1000000-247893 {
		t.Fatalf("gold after safe failure = %d", gold)
	}
	items, _ := store.Items(context.Background(), 2)
	target, _ := findSlotItem(items, 0, 20)
	if len(target.State) != 212 || target.State[175] != 2 || target.State[10]&0x1f != 4 {
		t.Fatalf("target after safe failure = level %d counter %d", target.State[10]&0x1f, target.State[175])
	}
	// Next safe attempt succeeds: level increases and failure counter clears.
	out = processUpgradeTicket80(context.Background(), store, cat, 2, 115, "[fighter]", plain, 102, upgradeTicketTestNow(), func(max int) (int, error) { return 0, nil })
	if !out.Committed || !out.Won || out.NewLevel != 5 || out.FailureCounterAfter != 0 || out.Remaining != 38 {
		t.Fatalf("safe success outcome = %+v", out)
	}
	items, _ = store.Items(context.Background(), 2)
	target, _ = findSlotItem(items, 0, 20)
	if target.State[10]&0x1f != 5 || target.State[175] != 0 {
		t.Fatalf("target after safe success = level %d counter %d", target.State[10]&0x1f, target.State[175])
	}
	if binary.LittleEndian.Uint32(out.Response[4:8]) != 38 || out.Response[10] != 0 || out.Response[12] != 0 || out.Response[13] != 5 {
		t.Fatalf("safe success receipt = %x", out.Response)
	}
}

func TestPaidUpgradeProtectionBlocksPenalty3AndWinsBadge(t *testing.T) {
	cat := testUpgradeTicketCatalog(t)
	state := seedEquipmentState(20, 101040031, 60, 12, 0, 0)
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO wallets(character_id,gold) VALUES(2,10000000)`, nil},
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,20,101040031,60,'test:paid-prot')`, nil},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?,'seed' FROM items WHERE character_id=2 AND origin='test:paid-prot'`, []any{state}},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,68,3037,2000),(2,69,2683432,2)`, nil},
	)
	plain := buildUpgradeTicketPlain(0, 0, 20, 101040031, 68, -1, 0, 0)
	out := processUpgradeTicket80(context.Background(), store, cat, 2, 85, "[fighter]", plain, 103, upgradeTicketTestNow(), func(max int) (int, error) { return 99999, nil })
	if !out.Committed || out.Won || out.Destroyed || out.OutputFailureResult != 2 || out.NewLevel != 0 || out.ConsumedProtection != 69 || out.ProtectionItem != 2683432 || out.Remaining != 1840 || out.GoldCost != 676728 || out.FailureResult != 2 || len(out.Rewards) != 0 {
		t.Fatalf("protected penalty3 outcome = %+v", out)
	}
	if binary.LittleEndian.Uint16(out.Response[8:10]) != 69 || out.Response[12] != 2 || out.Response[13] != 0 || out.Response[10] != 0 {
		t.Fatalf("protected penalty3 receipt = %x", out.Response)
	}
	gold, _ := store.Gold(context.Background(), 2)
	items, _ := store.Items(context.Background(), 2)
	target, ok := findSlotItem(items, 0, 20)
	if !ok {
		t.Fatal("protected penalty3 deleted target")
	}
	growth, _ := gamewire.StoredItemRecord(target).Growth()
	material, _ := findSlotItem(items, 0, 68)
	prot, _ := findSlotItem(items, 0, 69)
	if gold != 10000000-676728 || growth.Reinforcement != 0 || material.Quantity != 1840 || prot.Quantity != 1 {
		t.Fatalf("protected penalty3 state = gold %d growth %+v material %+v prot %+v", gold, growth, material, prot)
	}
	// Without a protection ticket, paid penalty3 destroys the target, charges
	// gold/material, and grants the catalog destruction bonus atomically.
	rule, err := cat.EquipmentRule(101040031)
	if err != nil {
		t.Fatal(err)
	}
	bonusItem, bonusCount, err := cat.DestructionBonus(catalog.UpgradeModeReinforce, 12, rule)
	if err != nil || bonusItem != 3243 || bonusCount == 0 {
		t.Fatalf("destruction bonus = %d x %d err=%v", bonusItem, bonusCount, err)
	}
	colorless, err := cat.DestructionColorless(101040031)
	if err != nil || colorless.Template != 3037 || colorless.Count == 0 {
		t.Fatalf("destruction colorless = %+v err=%v", colorless, err)
	}
	store2 := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO wallets(character_id,gold) VALUES(2,10000000)`, nil},
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,20,101040031,60,'test:paid-noprot')`, nil},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?,'seed' FROM items WHERE character_id=2 AND origin='test:paid-noprot'`, []any{state}},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,68,3037,2000)`, nil},
	)
	out = processUpgradeTicket80(context.Background(), store2, cat, 2, 85, "[fighter]", plain, 104, upgradeTicketTestNow(), func(max int) (int, error) { return 99999, nil })
	if !out.Committed || out.Won || !out.Destroyed || out.Replayed || out.FailureResult != 3 || out.OutputFailureResult != 3 || out.NewLevel != 12 || out.PreviousLevel != 12 || out.Remaining != 1840 || out.GoldCost != 676728 || out.MaterialCount != 160 || len(out.Rewards) != 2 {
		t.Fatalf("unprotected penalty3 outcome = %+v", out)
	}
	wantRewards := []gamewire.UpgradeTicketReward{
		{Slot: 121, Item: 3037, Count: colorless.Count},
		{Slot: 122, Item: bonusItem, Count: bonusCount},
	}
	if out.Rewards[0] != wantRewards[0] || out.Rewards[1] != wantRewards[1] {
		t.Fatalf("unprotected penalty3 rewards = %+v want %+v", out.Rewards, wantRewards)
	}
	if len(out.Response) != 64 || out.Response[12] != 3 || out.Response[13] != 12 || out.Response[19] != 2 {
		t.Fatalf("unprotected penalty3 receipt = %x rewards=%+v", out.Response, out.Rewards)
	}
	for i, want := range wantRewards {
		p := 20 + 10*i
		if int16(binary.LittleEndian.Uint16(out.Response[p:p+2])) != want.Slot ||
			binary.LittleEndian.Uint32(out.Response[p+2:p+6]) != want.Item ||
			binary.LittleEndian.Uint32(out.Response[p+6:p+10]) != want.Count {
			t.Fatalf("unprotected penalty3 receipt reward[%d] = %x want %+v", i, out.Response[p:p+10], want)
		}
	}
	gold2, _ := store2.Gold(context.Background(), 2)
	items2, _ := store2.Items(context.Background(), 2)
	material2, _ := findSlotItem(items2, 0, 68)
	if _, stillTarget := findSlotItem(items2, 0, 20); stillTarget {
		t.Fatal("unprotected penalty3 left destroyed target in items")
	}
	for _, want := range wantRewards {
		rewardStack, rewardOK := findSlotItem(items2, 0, uint16(want.Slot))
		if !rewardOK || rewardStack.Template != want.Item || rewardStack.Quantity != want.Count {
			t.Fatalf("unprotected penalty3 reward stack %+v ok=%v want %+v", rewardStack, rewardOK, want)
		}
	}
	if gold2 != 10000000-676728 || material2.Quantity != 1840 {
		t.Fatalf("unprotected penalty3 charged state = gold %d material %+v", gold2, material2)
	}
	replay := processUpgradeTicket80(context.Background(), store2, cat, 2, 85, "[fighter]", plain, 104, upgradeTicketTestNow(), func(max int) (int, error) { return 99999, nil })
	if !replay.Committed || !replay.Replayed || !replay.Destroyed || !bytes.Equal(replay.Response, out.Response) || len(replay.Rewards) != 2 || replay.Rewards[0] != out.Rewards[0] || replay.Rewards[1] != out.Rewards[1] {
		t.Fatalf("unprotected penalty3 replay = %+v first=%+v", replay, out)
	}
	goldReplay, _ := store2.Gold(context.Background(), 2)
	itemsReplay, _ := store2.Items(context.Background(), 2)
	materialReplay, _ := findSlotItem(itemsReplay, 0, 68)
	if goldReplay != gold2 || materialReplay.Quantity != 1840 {
		t.Fatalf("unprotected penalty3 replay double-applied gold=%d mat=%+v", goldReplay, materialReplay)
	}
	for _, want := range wantRewards {
		rewardReplay, rewardReplayOK := findSlotItem(itemsReplay, 0, uint16(want.Slot))
		if !rewardReplayOK || rewardReplay.Template != want.Item || rewardReplay.Quantity != want.Count {
			t.Fatalf("unprotected penalty3 replay reward %+v ok=%v want %+v", rewardReplay, rewardReplayOK, want)
		}
	}
}

func TestPaidUpgradeCommitReplayDoesNotDoubleCharge(t *testing.T) {
	cat := testUpgradeTicketCatalog(t)
	state := seedEquipmentState(20, 100050240, 60, 4, 0, 0)
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO wallets(character_id,gold) VALUES(2,500000)`, nil},
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,20,100050240,60,'test:paid-replay')`, nil},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?,'seed' FROM items WHERE character_id=2 AND origin='test:paid-replay'`, []any{state}},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,68,3037,100)`, nil},
	)
	plain := buildUpgradeTicketPlain(0, 0, 20, 100050240, 68, -1, 0, 0)
	first := processUpgradeTicket80(context.Background(), store, cat, 2, 85, "[fighter]", plain, 105, upgradeTicketTestNow(), func(max int) (int, error) { return 0, nil })
	if !first.Committed || !first.Won || first.Replayed || first.GoldCost != 70493 || first.Remaining != 50 || first.NewLevel != 5 {
		t.Fatalf("first paid outcome = %+v", first)
	}
	goldAfter, _ := store.Gold(context.Background(), 2)
	if goldAfter != 500000-70493 {
		t.Fatalf("gold after first = %d", goldAfter)
	}
	replay := processUpgradeTicket80(context.Background(), store, cat, 2, 85, "[fighter]", plain, 105, upgradeTicketTestNow(), func(max int) (int, error) { return 0, nil })
	if !replay.Committed || !replay.Replayed || !bytes.Equal(replay.Response, first.Response) {
		t.Fatalf("replay outcome = %+v response=%x first=%x", replay, replay.Response, first.Response)
	}
	goldReplay, _ := store.Gold(context.Background(), 2)
	items, _ := store.Items(context.Background(), 2)
	material, _ := findSlotItem(items, 0, 68)
	target, _ := findSlotItem(items, 0, 20)
	growth, _ := gamewire.StoredItemRecord(target).Growth()
	if goldReplay != goldAfter || material.Quantity != 50 || growth.Reinforcement != 5 {
		t.Fatalf("replay double-charged = gold %d vs %d material %+v growth %+v", goldReplay, goldAfter, material, growth)
	}
}

func TestPaidUpgradeDestructionNormalReward3243AndAmplifyReward3244(t *testing.T) {
	cat := testUpgradeTicketCatalog(t)
	coat, err := cat.EquipmentRule(100050240)
	if err != nil {
		t.Fatal(err)
	}
	// Normal +12 -> +13 without protection: 3037 x160, gold, destroy target,
	// grant 3243 x4 (12-10)^2 into the first empty bag slot.
	normalQuote, err := cat.RequirePaid(catalog.UpgradeModeReinforce, 12, coat, true, false, 0)
	if err != nil {
		t.Fatal(err)
	}
	if normalQuote.Material != 3037 || normalQuote.Count != 160 || normalQuote.Outcome.Penalty != 3 {
		t.Fatalf("normal +12 quote = %+v", normalQuote)
	}
	normalState := seedEquipmentState(20, 100050240, 60, 12, 0, 0)
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO wallets(character_id,gold) VALUES(2,10000000)`, nil},
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,20,100050240,60,'test:normal-destroy')`, nil},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?,'seed' FROM items WHERE character_id=2 AND origin='test:normal-destroy'`, []any{normalState}},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,68,3037,2000)`, nil},
	)
	normalPlain := buildUpgradeTicketPlain(0, 0, 20, 100050240, 68, -1, 0, 0)
	out := processUpgradeTicket80(context.Background(), store, cat, 2, 85, "[fighter]", normalPlain, 120, upgradeTicketTestNow(), func(max int) (int, error) { return 99999, nil })
	if !out.Committed || out.Won || !out.Destroyed || out.FailureResult != 3 || out.OutputFailureResult != 3 || out.NewLevel != 12 || out.MaterialCount != 160 || out.Remaining != 1840 || out.GoldCost != normalQuote.Gold || len(out.Rewards) != 2 {
		t.Fatalf("normal destruction outcome = %+v", out)
	}
	if out.Rewards[0] != (gamewire.UpgradeTicketReward{Slot: 121, Item: 3037, Count: 27}) ||
		out.Rewards[1] != (gamewire.UpgradeTicketReward{Slot: 122, Item: 3243, Count: 4}) {
		t.Fatalf("normal destruction rewards = %+v", out.Rewards)
	}
	if len(out.Response) != 64 || out.Response[12] != 3 || out.Response[13] != 12 || out.Response[19] != 2 {
		t.Fatalf("normal destruction receipt = %x", out.Response)
	}
	for i, want := range []gamewire.UpgradeTicketReward{{Slot: 121, Item: 3037, Count: 27}, {Slot: 122, Item: 3243, Count: 4}} {
		p := 20 + 10*i
		if int16(binary.LittleEndian.Uint16(out.Response[p:p+2])) != want.Slot ||
			binary.LittleEndian.Uint32(out.Response[p+2:p+6]) != want.Item ||
			binary.LittleEndian.Uint32(out.Response[p+6:p+10]) != want.Count {
			t.Fatalf("normal destruction receipt reward[%d] = %x want %+v", i, out.Response[p:p+10], want)
		}
	}
	gold, _ := store.Gold(context.Background(), 2)
	items, _ := store.Items(context.Background(), 2)
	material, _ := findSlotItem(items, 0, 68)
	colorless, colorlessOK := findSlotItem(items, 0, 121)
	reward, rewardOK := findSlotItem(items, 0, 122)
	if gold != 10000000-normalQuote.Gold || material.Quantity != 1840 || !colorlessOK || colorless.Template != 3037 || colorless.Quantity != 27 ||
		!rewardOK || reward.Template != 3243 || reward.Quantity != 4 {
		t.Fatalf("normal destruction state = gold %d material %+v colorless %+v ok=%v reward %+v ok=%v", gold, material, colorless, colorlessOK, reward, rewardOK)
	}
	if _, targetStill := findSlotItem(items, 0, 20); targetStill {
		t.Fatal("normal destruction kept target")
	}

	// Amplify +11 -> +12 without protection: 3242 x12, gold, destroy target,
	// grant 3037 x27 (colorless) plus 3244 x1 ((11-10)^2 * 1.0).
	ampQuote, err := cat.RequirePaid(catalog.UpgradeModeAmplify, 11, coat, true, false, 0)
	if err != nil {
		t.Fatal(err)
	}
	if ampQuote.Material != 3242 || ampQuote.Count != 12 || ampQuote.Outcome.Penalty != 3 {
		t.Fatalf("amplify +11 quote = %+v", ampQuote)
	}
	ampState := seedEquipmentState(20, 100050240, 60, 11, 1, 11)
	store2 := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO wallets(character_id,gold) VALUES(2,10000000)`, nil},
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,20,100050240,60,'test:amp-destroy')`, nil},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?,'seed' FROM items WHERE character_id=2 AND origin='test:amp-destroy'`, []any{ampState}},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,68,3242,100)`, nil},
	)
	ampPlain := buildUpgradeTicketPlain(1, 0, 20, 100050240, 68, -1, 0, 0)
	out = processUpgradeTicket80(context.Background(), store2, cat, 2, 85, "[fighter]", ampPlain, 121, upgradeTicketTestNow(), func(max int) (int, error) { return 99999, nil })
	if !out.Committed || out.Won || !out.Destroyed || out.FailureResult != 3 || out.OutputFailureResult != 3 || out.NewLevel != 11 || out.PreviousLevel != 11 || out.MaterialCount != 12 || out.Remaining != 88 || out.GoldCost != ampQuote.Gold || len(out.Rewards) != 2 {
		t.Fatalf("amplify destruction outcome = %+v", out)
	}
	if out.Rewards[0] != (gamewire.UpgradeTicketReward{Slot: 121, Item: 3037, Count: 27}) ||
		out.Rewards[1] != (gamewire.UpgradeTicketReward{Slot: 122, Item: 3244, Count: 1}) {
		t.Fatalf("amplify destruction rewards = %+v", out.Rewards)
	}
	if len(out.Response) != 64 || out.Response[12] != 3 || out.Response[13] != 11 || out.Response[19] != 2 {
		t.Fatalf("amplify destruction receipt = %x", out.Response)
	}
	gold2, _ := store2.Gold(context.Background(), 2)
	items2, _ := store2.Items(context.Background(), 2)
	material2, _ := findSlotItem(items2, 0, 68)
	colorless2, colorless2OK := findSlotItem(items2, 0, 121)
	reward2, reward2OK := findSlotItem(items2, 0, 122)
	if gold2 != 10000000-ampQuote.Gold || material2.Quantity != 88 || !colorless2OK || colorless2.Template != 3037 || colorless2.Quantity != 27 ||
		!reward2OK || reward2.Template != 3244 || reward2.Quantity != 1 {
		t.Fatalf("amplify destruction state = gold %d material %+v colorless %+v ok=%v reward %+v ok=%v", gold2, material2, colorless2, colorless2OK, reward2, reward2OK)
	}
	if _, targetStill := findSlotItem(items2, 0, 20); targetStill {
		t.Fatal("amplify destruction kept target")
	}
}

func TestPaidUpgradeDestructionRewardMergeAndStackLimit(t *testing.T) {
	cat := testUpgradeTicketCatalog(t)
	def, ok := cat.StackableDef(3243)
	if !ok {
		t.Fatal("3243 stackable definition missing")
	}
	limit := catalog.EffectiveStackLimit(def.StackLimit)
	if limit < 10 {
		t.Fatalf("3243 stack limit = %d", limit)
	}
	state := seedEquipmentState(20, 100050240, 60, 12, 0, 0)
	run := func(seed string, frame uint16) (upgradeTicketOutcome, *characters.Store) {
		store := openUpgradeTicketTestStore(t,
			upgradeTicketTestSeed{`INSERT INTO wallets(character_id,gold) VALUES(2,10000000)`, nil},
			upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,20,100050240,60,'test:merge-destroy')`, nil},
			upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?,'seed' FROM items WHERE character_id=2 AND origin='test:merge-destroy'`, []any{state}},
			upgradeTicketTestSeed{seed, nil},
		)
		plain := buildUpgradeTicketPlain(0, 0, 20, 100050240, 68, -1, 0, 0)
		out := processUpgradeTicket80(context.Background(), store, cat, 2, 85, "[fighter]", plain, frame, upgradeTicketTestNow(), func(max int) (int, error) { return 99999, nil })
		return out, store
	}
	// Existing material-page stacks (3037 at 121, 3243 at 130) absorb both
	// rewards; no new slot is allocated.
	out, store := run(`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,68,3037,2000),(2,121,3037,100),(2,130,3243,2)`, 122)
	want := []gamewire.UpgradeTicketReward{{Slot: 121, Item: 3037, Count: 27}, {Slot: 130, Item: 3243, Count: 4}}
	if !out.Committed || !out.Destroyed || len(out.Rewards) != 2 || out.Rewards[0] != want[0] || out.Rewards[1] != want[1] {
		t.Fatalf("merge destruction outcome = %+v rewards=%+v want=%+v", out, out.Rewards, want)
	}
	if len(out.Response) != 64 || out.Response[19] != 2 {
		t.Fatalf("merge destruction receipt = %x", out.Response)
	}
	items, _ := store.Items(context.Background(), 2)
	if merged3037, ok := findSlotItem(items, 0, 121); !ok || merged3037.Template != 3037 || merged3037.Quantity != 127 {
		t.Fatalf("merged 3037 stack = %+v ok=%v", merged3037, ok)
	}
	if merged3243, ok := findSlotItem(items, 0, 130); !ok || merged3243.Template != 3243 || merged3243.Quantity != 6 {
		t.Fatalf("merged 3243 stack = %+v ok=%v", merged3243, ok)
	}
	for _, slot := range []uint16{9, 122} {
		if _, exists := findSlotItem(items, 0, slot); exists {
			t.Fatalf("merge destruction unexpectedly allocated slot %d", slot)
		}
	}
	// Existing 3243 at limit-3 cannot absorb 4; 3037 merges into 121 and 3243
	// goes to the first free material-page slot 122.
	fullSeed := fmt.Sprintf(`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,68,3037,2000),(2,121,3037,100),(2,130,3243,%d)`, limit-3)
	out, store = run(fullSeed, 123)
	want = []gamewire.UpgradeTicketReward{{Slot: 121, Item: 3037, Count: 27}, {Slot: 122, Item: 3243, Count: 4}}
	if !out.Committed || !out.Destroyed || len(out.Rewards) != 2 || out.Rewards[0] != want[0] || out.Rewards[1] != want[1] {
		t.Fatalf("stack-limit destruction outcome = %+v rewards=%+v want=%+v", out, out.Rewards, want)
	}
	items, _ = store.Items(context.Background(), 2)
	full, _ := findSlotItem(items, 0, 130)
	fresh, freshOK := findSlotItem(items, 0, 122)
	if full.Quantity != limit-3 || !freshOK || fresh.Template != 3243 || fresh.Quantity != 4 {
		t.Fatalf("stack-limit result full=%+v fresh=%+v ok=%v limit=%d", full, fresh, freshOK, limit)
	}
}

func TestPaidUpgradeDestructionColorlessMergesIntoConsumedSlot(t *testing.T) {
	cat := testUpgradeTicketCatalog(t)
	coat, err := cat.EquipmentRule(100050240)
	if err != nil {
		t.Fatal(err)
	}
	quote, err := cat.RequirePaid(catalog.UpgradeModeReinforce, 12, coat, true, false, 0)
	if err != nil {
		t.Fatal(err)
	}
	state := seedEquipmentState(20, 100050240, 60, 12, 0, 0)
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO wallets(character_id,gold) VALUES(2,10000000)`, nil},
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,20,100050240,60,'test:consumed-merge')`, nil},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?,'seed' FROM items WHERE character_id=2 AND origin='test:consumed-merge'`, []any{state}},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,122,3037,2000)`, nil},
	)
	plain := buildUpgradeTicketPlain(0, 0, 20, 100050240, 122, -1, 0, 0)
	out := processUpgradeTicket80(context.Background(), store, cat, 2, 85, "[fighter]", plain, 124, upgradeTicketTestNow(), func(max int) (int, error) { return 99999, nil })
	want := []gamewire.UpgradeTicketReward{{Slot: 122, Item: 3037, Count: 27}, {Slot: 121, Item: 3243, Count: 4}}
	if !out.Committed || !out.Destroyed || len(out.Rewards) != 2 || out.Rewards[0] != want[0] || out.Rewards[1] != want[1] {
		t.Fatalf("consumed-slot merge outcome = %+v rewards=%+v want=%+v", out, out.Rewards, want)
	}
	if len(out.Response) != 64 || out.Response[19] != 2 {
		t.Fatalf("consumed-slot merge receipt = %x", out.Response)
	}
	gold, _ := store.Gold(context.Background(), 2)
	items, _ := store.Items(context.Background(), 2)
	merged, ok := findSlotItem(items, 0, 122)
	if !ok || merged.Template != 3037 || merged.Quantity != 1867 {
		t.Fatalf("consumed-slot merged 3037 = %+v ok=%v want 1867", merged, ok)
	}
	bonus, bonusOK := findSlotItem(items, 0, 121)
	if !bonusOK || bonus.Template != 3243 || bonus.Quantity != 4 {
		t.Fatalf("consumed-slot bonus = %+v ok=%v", bonus, bonusOK)
	}
	if gold != 10000000-quote.Gold {
		t.Fatalf("consumed-slot gold = %d want %d", gold, 10000000-quote.Gold)
	}
	replay := processUpgradeTicket80(context.Background(), store, cat, 2, 85, "[fighter]", plain, 124, upgradeTicketTestNow(), func(max int) (int, error) { return 99999, nil })
	if !replay.Committed || !replay.Replayed || len(replay.Rewards) != 2 || replay.Rewards[0] != want[0] || replay.Rewards[1] != want[1] {
		t.Fatalf("consumed-slot replay = %+v", replay)
	}
	itemsReplay, _ := store.Items(context.Background(), 2)
	if mergedReplay, ok := findSlotItem(itemsReplay, 0, 122); !ok || mergedReplay.Quantity != 1867 {
		t.Fatalf("consumed-slot replay doubled 3037 = %+v ok=%v", mergedReplay, ok)
	}
	if bonusReplay, ok := findSlotItem(itemsReplay, 0, 121); !ok || bonusReplay.Quantity != 4 {
		t.Fatalf("consumed-slot replay doubled 3243 = %+v ok=%v", bonusReplay, ok)
	}
}

func TestPaidUpgradeDestructionAmplifyLiveFixtureMerge(t *testing.T) {
	cat := testUpgradeTicketCatalog(t)
	coat, err := cat.EquipmentRule(100050240)
	if err != nil {
		t.Fatalf("coat rule: %v", err)
	}
	quote, err := cat.RequirePaid(catalog.UpgradeModeAmplify, 11, coat, true, false, 0)
	if err != nil {
		t.Fatalf("amplify quote: %v", err)
	}
	if quote.Material != 3242 || quote.Count != 12 {
		t.Fatalf("amplify quote = %+v", quote)
	}
	state := seedEquipmentState(20, 100050240, 60, 11, 1, 11)
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO wallets(character_id,gold) VALUES(2,10000000)`, nil},
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,20,100050240,60,'test:amp-live-like')`, nil},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?,'seed' FROM items WHERE character_id=2 AND origin='test:amp-live-like'`, []any{state}},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,122,3037,539),(2,123,3242,1947),(2,128,3244,1)`, nil},
	)
	plain := buildUpgradeTicketPlain(1, 0, 20, 100050240, 123, -1, 0, 0)
	out := processUpgradeTicket80(context.Background(), store, cat, 2, 85, "[fighter]", plain, 125, upgradeTicketTestNow(), func(max int) (int, error) { return 99999, nil })
	want := []gamewire.UpgradeTicketReward{{Slot: 122, Item: 3037, Count: 27}, {Slot: 128, Item: 3244, Count: 1}}
	if !out.Committed || !out.Destroyed || out.FailureResult != 3 || out.MaterialCount != 12 || out.Remaining != 1935 || len(out.Rewards) != 2 || out.Rewards[0] != want[0] || out.Rewards[1] != want[1] {
		t.Fatalf("amp live-like outcome = %+v rewards=%+v want=%+v", out, out.Rewards, want)
	}
	if len(out.Response) != 64 || out.Response[19] != 2 {
		t.Fatalf("amp live-like receipt = %x", out.Response)
	}
	gold, _ := store.Gold(context.Background(), 2)
	items, _ := store.Items(context.Background(), 2)
	colorless, colorlessOK := findSlotItem(items, 0, 122)
	material, _ := findSlotItem(items, 0, 123)
	bonus, bonusOK := findSlotItem(items, 0, 128)
	if !colorlessOK || colorless.Template != 3037 || colorless.Quantity != 566 ||
		material.Quantity != 1935 || !bonusOK || bonus.Template != 3244 || bonus.Quantity != 2 ||
		gold != 10000000-quote.Gold {
		t.Fatalf("amp live-like state gold=%d colorless=%+v ok=%v material=%+v bonus=%+v ok=%v", gold, colorless, colorlessOK, material, bonus, bonusOK)
	}
	if _, targetStill := findSlotItem(items, 0, 20); targetStill {
		t.Fatal("amp live-like kept target")
	}
}

func TestPaidUpgradeDestructionRewardMaterialPageFullRejects(t *testing.T) {
	cat := testUpgradeTicketCatalog(t)
	state := seedEquipmentState(20, 100050240, 60, 12, 0, 0)
	rows := make([]string, 0, 57)
	for slot := 121; slot <= 176; slot++ {
		rows = append(rows, fmt.Sprintf("(2,%d,3242,1)", slot))
	}
	rows = append(rows, "(2,68,3037,2000)")
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO wallets(character_id,gold) VALUES(2,10000000)`, nil},
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,20,100050240,60,'test:full-page')`, nil},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?,'seed' FROM items WHERE character_id=2 AND origin='test:full-page'`, []any{state}},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES ` + strings.Join(rows, ","), nil},
	)
	plain := buildUpgradeTicketPlain(0, 0, 20, 100050240, 68, -1, 0, 0)
	out := processUpgradeTicket80(context.Background(), store, cat, 2, 85, "[fighter]", plain, 126, upgradeTicketTestNow(), func(max int) (int, error) { return 99999, nil })
	if out.Committed || !out.Rejected || out.Destroyed || len(out.Rewards) != 0 || len(out.Response) != 4 || !strings.Contains(out.Err, "No room for destruction reward") {
		t.Fatalf("full material page outcome = %+v", out)
	}
	gold, _ := store.Gold(context.Background(), 2)
	items, _ := store.Items(context.Background(), 2)
	material, _ := findSlotItem(items, 0, 68)
	target, targetOK := findSlotItem(items, 0, 20)
	if gold != 10000000 || material.Quantity != 2000 || !targetOK {
		t.Fatalf("full material page mutated gold=%d material=%+v target=%+v ok=%v", gold, material, target, targetOK)
	}
	growth, _ := gamewire.StoredItemRecord(target).Growth()
	if growth.Reinforcement != 12 {
		t.Fatalf("full material page target growth = %+v", growth)
	}
	for slot := 121; slot <= 176; slot++ {
		it, ok := findSlotItem(items, 0, uint16(slot))
		if !ok || it.Template != 3242 || it.Quantity != 1 {
			t.Fatalf("full material page slot %d changed: %+v ok=%v", slot, it, ok)
		}
	}
	for _, slot := range []uint16{9, 10, 11} {
		if _, exists := findSlotItem(items, 0, slot); exists {
			t.Fatalf("full material page leaked reward into slot %d", slot)
		}
	}
}

func TestPaidAndPortableUseUpgradePotionWhileSafeIgnores(t *testing.T) {
	cat := testUpgradeTicketCatalog(t)
	ctx := context.Background()
	paidState := seedEquipmentState(20, 100050240, 60, 4, 0, 0)
	safeState := seedEquipmentState(21, 101040582, 60, 4, 0, 0)
	safeState[175] = 1
	weaponState := seedEquipmentState(22, 101040031, 60, 10, 0, 0)
	store := openUpgradeTicketTestStore(t,
		upgradeTicketTestSeed{`INSERT INTO characters(id,account,slot,name,name_key,profession,options,created_at,source_sha256) VALUES(2,'local-stage1',0,'Potion','potion',0,zeroblob(12),'test','test')`, nil},
		upgradeTicketTestSeed{`INSERT INTO wallets(character_id,gold) VALUES(2,5000000)`, nil},
		upgradeTicketTestSeed{`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,20,100050240,60,'test:pot-paid'),(2,0,21,101040582,60,'test:pot-safe'),(2,0,22,101040031,60,'test:pot-port'),(2,0,23,100100171,50,'test:pot-fixed')`, nil},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?,'seed' FROM items WHERE character_id=2 AND origin='test:pot-paid'`, []any{paidState}},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?,'seed' FROM items WHERE character_id=2 AND origin='test:pot-safe'`, []any{safeState}},
		upgradeTicketTestSeed{`INSERT INTO item_growth(item_id,character_id,state,updated_at) SELECT id,character_id,?,'seed' FROM items WHERE character_id=2 AND origin='test:pot-port'`, []any{weaponState}},
		upgradeTicketTestSeed{`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,68,3037,100),(2,69,10327281,200),(2,70,2682844,1),(2,71,7851,1),(2,72,10004744,2)`, nil},
	)
	if err := store.OpenUpgradePotionState(ctx); err != nil {
		t.Fatal(err)
	}
	now := upgradeTicketTestNow()
	if _, err := store.UseUpgradePotion(ctx, characters.UpgradePotionUse{Role: 2, Slot: 72, Template: 10004744, Mode: 0, Group: 351, Bonus: 3000, DurationMs: 180000, NowMs: now.UnixMilli()}); err != nil {
		t.Fatal(err)
	}
	// Paid non-safe at +4: base 80000 + bonus 3000 = 83000; roll 82999 wins
	// whereas it would fail without the potion.
	paidPlain := buildUpgradeTicketPlain(0, 0, 20, 100050240, 68, -1, 0, 0)
	out := processUpgradeTicket80(ctx, store, cat, 2, 85, "[fighter]", paidPlain, 110, now, func(max int) (int, error) { return 82999, nil })
	if !out.Committed || !out.Won || out.ChanceBase != 80000 || out.Chance != 83000 || out.PotionBonus != 3000 || out.PotionItem != 10004744 {
		t.Fatalf("paid potion outcome = %+v", out)
	}
	// Paid Safe at +4 with failureCounter=1: base 85000, must ignore the active
	// potion (which would make 88000). Roll 86000 must therefore fail.
	safePlain := buildUpgradeTicketPlain(0, 0, 21, 101040582, 69, -1, 0, 1)
	out = processUpgradeTicket80(ctx, store, cat, 2, 115, "[fighter]", safePlain, 111, now, func(max int) (int, error) { return 86000, nil })
	if !out.Committed || out.Won || out.Chance != 85000 || out.ChanceBase != 85000 || out.PotionBonus != 0 || out.OutputFailureResult != 1 || out.FailureCounterAfter != 2 {
		t.Fatalf("safe ignored-potion outcome = %+v", out)
	}
	// Portable 2682844 on +10 weapon: base 25000 + 3000 = 28000; roll 27000
	// wins whereas it would fail without the potion.
	portPlain := buildUpgradeTicketPlain(0, 0, 22, 101040031, 70, -1, 0, 0)
	out = processUpgradeTicket80(ctx, store, cat, 2, 85, "[fighter]", portPlain, 112, now, func(max int) (int, error) { return 27000, nil })
	if !out.Committed || !out.Won || out.ChanceBase != 25000 || out.Chance != 28000 || out.PotionBonus != 3000 || out.NewLevel != 11 {
		t.Fatalf("portable potion outcome = %+v", out)
	}
	// Fixed ticket ignores the potion: 7851 rolls on the 0..99 percent scale.
	fixedPlain := buildUpgradeTicketPlain(0, 0, 23, 100100171, 71, -1, 0, 0)
	out = processUpgradeTicket80(ctx, store, cat, 2, 85, "[fighter]", fixedPlain, 113, now, func(max int) (int, error) {
		if max != 100 {
			t.Fatalf("fixed ticket used denominator %d, want 100", max)
		}
		return 99, nil
	})
	if !out.Committed || !out.Won || out.NewLevel != 1 || out.PotionBonus != 0 || out.Chance != 100 || out.ChanceBase != 0 || out.Method != 1 {
		t.Fatalf("fixed ignored-potion outcome = %+v", out)
	}
	items, _ := store.Items(ctx, 2)
	potion, ok := findSlotItem(items, 0, 72)
	if !ok || potion.Quantity != 1 {
		t.Fatalf("active potion stack after use = %+v ok=%v", potion, ok)
	}
	effects, err := store.UpgradePotionEffects(ctx, 2, now.UnixMilli()+1500)
	if err != nil || len(effects) != 1 || effects[0].Item != 10004744 || effects[0].RemainingSeconds(now.UnixMilli()+1500) != 179 {
		t.Fatalf("active effects = %+v err=%v", effects, err)
	}
}
