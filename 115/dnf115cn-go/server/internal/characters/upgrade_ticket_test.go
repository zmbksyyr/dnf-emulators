package characters

import (
	"bytes"
	"context"
	"encoding/binary"
	"testing"
)

func TestCommitUpgradeTicketOncePersistsGrowthStackablesAndReplay(t *testing.T) {
	ctx := context.Background()
	s, err := Open(":memory:", Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	if err := s.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	if _, err := s.db.Exec(`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,13,100100171,50,'test:op80:target')`); err != nil {
		t.Fatal(err)
	}
	if _, err := s.db.Exec(`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,68,7851,1)`); err != nil {
		t.Fatal(err)
	}
	var targetID int64
	if err := s.db.QueryRow(`SELECT id FROM items WHERE character_id=2 AND space=0 AND slot=13`).Scan(&targetID); err != nil {
		t.Fatal(err)
	}
	before := make([]byte, 212)
	binary.LittleEndian.PutUint16(before[0:2], 13)
	binary.LittleEndian.PutUint32(before[2:6], 100100171)
	binary.LittleEndian.PutUint16(before[11:13], 50)
	after := append([]byte(nil), before...)
	after[10] = 1 // reinforcement +1, high bits preserved as zero
	response := make([]byte, 44)
	response[0] = 1
	response[13] = 1
	hash := bytes.Repeat([]byte{0x11}, 32)
	commit := UpgradeTicketCommit{
		CharacterID: 2, OperationKey: "upgrade-ticket:2:1:1111111111111111", RequestHash: hash, Response: response,
		TargetItemID: targetID, TargetTemplate: 100100171, TargetSpace: 0, TargetSlot: 13,
		TargetBefore: before, TargetAfter: after,
		Stackables: []StackableDelta{{Slot: 68, Template: 7851, Before: 1, After: 0}},
	}
	first, err := s.CommitUpgradeTicketOnce(ctx, commit)
	if err != nil {
		t.Fatalf("first commit: %v", err)
	}
	if first.Replayed || !bytes.Equal(first.Response, response) {
		t.Fatalf("first result replayed=%v response=%x", first.Replayed, first.Response)
	}
	items, err := s.Items(ctx, 2)
	if err != nil {
		t.Fatal(err)
	}
	foundTarget, foundTicket := false, false
	for _, it := range items {
		if it.ID == targetID {
			foundTarget = true
			if len(it.State) != 212 || it.State[10]&0x1f != 1 || binary.LittleEndian.Uint32(it.State[2:6]) != 100100171 {
				t.Fatalf("target state after commit = %x", it.State)
			}
		}
		if it.ID == 0 && it.Slot == 68 {
			foundTicket = true
		}
	}
	if !foundTarget || foundTicket {
		t.Fatalf("after commit target=%v ticket-still-present=%v", foundTarget, foundTicket)
	}
	stored, hit, err := s.LookupItemUseReplay(ctx, 2, commit.OperationKey, hash)
	if err != nil || !hit || !bytes.Equal(stored, response) {
		t.Fatalf("replay lookup hit=%v err=%v stored=%x", hit, err, stored)
	}
	second, err := s.CommitUpgradeTicketOnce(ctx, commit)
	if err != nil || !second.Replayed || !bytes.Equal(second.Response, response) {
		t.Fatalf("second commit replayed=%v err=%v response=%x", second.Replayed, err, second.Response)
	}
	conflict := commit
	conflict.RequestHash = bytes.Repeat([]byte{0x22}, 32)
	if _, err := s.CommitUpgradeTicketOnce(ctx, conflict); err == nil {
		t.Fatal("same operation key with different request hash accepted")
	}
}

func TestCommitUpgradeTicketOnceMultiStackableAndRollback(t *testing.T) {
	ctx := context.Background()
	s, err := Open(":memory:", Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	if err := s.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	if _, err := s.db.Exec(`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,3,14,100050240,60,'test:op80:worn')`); err != nil {
		t.Fatal(err)
	}
	if _, err := s.db.Exec(`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,68,8234,2),(2,69,10007370,1)`); err != nil {
		t.Fatal(err)
	}
	var targetID int64
	if err := s.db.QueryRow(`SELECT id FROM items WHERE character_id=2 AND space=3 AND slot=14`).Scan(&targetID); err != nil {
		t.Fatal(err)
	}
	before := make([]byte, 212)
	binary.LittleEndian.PutUint16(before[0:2], 14)
	binary.LittleEndian.PutUint32(before[2:6], 100050240)
	binary.LittleEndian.PutUint16(before[11:13], 60)
	before[10] = 0xa3 // high bits 0xa0 + reinforcement 3
	before[19] = 3
	binary.LittleEndian.PutUint16(before[20:22], 5)
	before[148] = 0x44
	if _, err := s.db.Exec(`INSERT INTO item_growth(item_id,character_id,state,updated_at) VALUES(?,2,?,'seed')`, targetID, before); err != nil {
		t.Fatal(err)
	}
	after := append([]byte(nil), before...)
	after[10] = 0xa5 // reinforcement +3 -> +5, preserve high bits and amplify fields
	response := make([]byte, 44)
	response[0] = 1
	hash := bytes.Repeat([]byte{0x33}, 32)
	baseCommit := UpgradeTicketCommit{
		CharacterID: 2, OperationKey: "upgrade-ticket:2:2:2222222222222222", RequestHash: hash, Response: response,
		TargetItemID: targetID, TargetTemplate: 100050240, TargetSpace: 3, TargetSlot: 14,
		TargetBefore: before, TargetAfter: after,
		Stackables: []StackableDelta{
			{Slot: 68, Template: 8234, Before: 2, After: 1},
			{Slot: 69, Template: 10007370, Before: 1, After: 0},
		},
	}
	// Wrong observed quantity must roll back every change and leave no replay.
	bad := baseCommit
	bad.Stackables = append([]StackableDelta(nil), baseCommit.Stackables...)
	bad.Stackables[1].Before = 2
	if _, err := s.CommitUpgradeTicketOnce(ctx, bad); err == nil {
		t.Fatal("wrong stackable quantity accepted")
	}
	if _, hit, err := s.LookupItemUseReplay(ctx, 2, bad.OperationKey, hash); err != nil || hit {
		t.Fatalf("failed commit wrote replay hit=%v err=%v", hit, err)
	}
	var qty2 int
	if err := s.db.QueryRow(`SELECT quantity FROM stackable_items WHERE character_id=2 AND slot=68`).Scan(&qty2); err != nil || qty2 != 2 {
		t.Fatalf("rollback changed slot68 quantity=%d err=%v", qty2, err)
	}
	if _, err := s.CommitUpgradeTicketOnce(ctx, baseCommit); err != nil {
		t.Fatalf("valid multi-stackable commit: %v", err)
	}
	items, err := s.Items(ctx, 2)
	if err != nil {
		t.Fatal(err)
	}
	seen68, seen69, seenTarget := 0, 0, false
	for _, it := range items {
		if it.ID == 0 && it.Slot == 68 {
			seen68++
			if it.Quantity != 1 {
				t.Fatalf("slot68 quantity=%d want 1", it.Quantity)
			}
		}
		if it.ID == 0 && it.Slot == 69 {
			seen69++
		}
		if it.ID == targetID {
			seenTarget = true
			if len(it.State) != 212 || it.State[10] != 0xa5 || it.State[19] != 3 || binary.LittleEndian.Uint16(it.State[20:22]) != 5 || it.State[148] != 0x44 {
				t.Fatalf("target preserved state mismatch: %x", it.State)
			}
		}
	}
	if seen68 != 1 || seen69 != 0 || !seenTarget {
		t.Fatalf("post-commit rows slot68=%d slot69=%d target=%v", seen68, seen69, seenTarget)
	}
}

func TestCommitUpgradeTicketDestroyTargetAtomicRollbackAndReplay(t *testing.T) {
	ctx := context.Background()
	s, err := Open(":memory:", Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	if err := s.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	if err := s.OpenQuests(ctx); err != nil {
		t.Fatal(err)
	}
	if _, err := s.db.Exec(`INSERT INTO wallets(character_id,gold) VALUES(2,10000000)`); err != nil {
		t.Fatal(err)
	}
	if _, err := s.db.Exec(`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES
		(2,3,14,100050240,60,'test:destroy:target'),
		(2,0,10,100100171,50,'test:destroy:blocker')`); err != nil {
		t.Fatal(err)
	}
	if _, err := s.db.Exec(`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,68,3037,200)`); err != nil {
		t.Fatal(err)
	}
	var targetID int64
	if err := s.db.QueryRow(`SELECT id FROM items WHERE character_id=2 AND origin='test:destroy:target'`).Scan(&targetID); err != nil {
		t.Fatal(err)
	}
	state := make([]byte, 212)
	binary.LittleEndian.PutUint16(state[0:2], 14)
	binary.LittleEndian.PutUint32(state[2:6], 100050240)
	binary.LittleEndian.PutUint16(state[11:13], 60)
	state[10] = 12
	if _, err := s.db.Exec(`INSERT INTO item_growth(item_id,character_id,state,updated_at) VALUES(?,2,?,'seed')`, targetID, state); err != nil {
		t.Fatal(err)
	}
	if _, err := s.db.Exec(`INSERT INTO item_random_options(item_id,option_count,type0,type1,type2,value10,value11,value12,value20,value21,value22,source) VALUES(?,1,0,0,0,0,0,0,0,0,0,'seed')`, targetID); err != nil {
		t.Fatal(err)
	}
	response := make([]byte, 56)
	response[0] = 1
	response[12] = 3
	response[13] = 12
	response[19] = 1
	binary.LittleEndian.PutUint16(response[20:22], 9)
	binary.LittleEndian.PutUint32(response[22:26], 3243)
	binary.LittleEndian.PutUint32(response[26:30], 4)
	hash := bytes.Repeat([]byte{0x44}, 32)
	commit := UpgradeTicketCommit{
		CharacterID: 2, OperationKey: "upgrade-ticket:2:3:4444444444444444", RequestHash: hash, Response: response,
		TargetItemID: targetID, TargetTemplate: 100050240, TargetSpace: 3, TargetSlot: 14,
		TargetBefore: state, TargetAfter: state,
		GoldBefore: 10000000, GoldCost: 676728,
		Stackables:      []StackableDelta{{Slot: 68, Template: 3037, Before: 200, After: 40}},
		DestroyTarget:   true,
		StackableGrants: []StackableGrant{{Slot: 10, Template: 3243, Quantity: 4}},
	}
	// Slot 10 is occupied by a bag equipment row: the whole transaction must roll
	// back, leaving target/state/options/wallet/material untouched and no replay.
	if _, err := s.CommitUpgradeTicketOnce(ctx, commit); err == nil {
		t.Fatal("destroy commit with occupied reward slot succeeded")
	}
	if _, hit, err := s.LookupItemUseReplay(ctx, 2, commit.OperationKey, hash); err != nil || hit {
		t.Fatalf("failed destroy commit wrote replay hit=%v err=%v", hit, err)
	}
	assertUntouched := func() {
		t.Helper()
		var gold, qty, growthRows, optionRows int
		var targetRows int
		_ = s.db.QueryRow(`SELECT gold FROM wallets WHERE character_id=2`).Scan(&gold)
		_ = s.db.QueryRow(`SELECT quantity FROM stackable_items WHERE character_id=2 AND slot=68`).Scan(&qty)
		_ = s.db.QueryRow(`SELECT COUNT(*) FROM items WHERE id=?`, targetID).Scan(&targetRows)
		_ = s.db.QueryRow(`SELECT COUNT(*) FROM item_growth WHERE item_id=?`, targetID).Scan(&growthRows)
		_ = s.db.QueryRow(`SELECT COUNT(*) FROM item_random_options WHERE item_id=?`, targetID).Scan(&optionRows)
		if gold != 10000000 || qty != 200 || targetRows != 1 || growthRows != 1 || optionRows != 1 {
			t.Fatalf("rollback state gold=%d qty=%d target=%d growth=%d options=%d", gold, qty, targetRows, growthRows, optionRows)
		}
	}
	assertUntouched()
	commit.StackableGrants[0].Slot = 9
	first, err := s.CommitUpgradeTicketOnce(ctx, commit)
	if err != nil || first.Replayed || !bytes.Equal(first.Response, response) {
		t.Fatalf("valid destroy commit replayed=%v err=%v response=%x", first.Replayed, err, first.Response)
	}
	var gold, qty int
	var targetRows, growthRows, optionRows, rewardRows int
	_ = s.db.QueryRow(`SELECT gold FROM wallets WHERE character_id=2`).Scan(&gold)
	_ = s.db.QueryRow(`SELECT quantity FROM stackable_items WHERE character_id=2 AND slot=68`).Scan(&qty)
	_ = s.db.QueryRow(`SELECT COUNT(*) FROM items WHERE id=?`, targetID).Scan(&targetRows)
	_ = s.db.QueryRow(`SELECT COUNT(*) FROM item_growth WHERE item_id=?`, targetID).Scan(&growthRows)
	_ = s.db.QueryRow(`SELECT COUNT(*) FROM item_random_options WHERE item_id=?`, targetID).Scan(&optionRows)
	var rewardTemplate, rewardQty int
	if err := s.db.QueryRow(`SELECT COUNT(*), COALESCE(MAX(template),0), COALESCE(MAX(quantity),0) FROM stackable_items WHERE character_id=2 AND slot=9`).Scan(&rewardRows, &rewardTemplate, &rewardQty); err != nil {
		t.Fatal(err)
	}
	if gold != 10000000-676728 || qty != 40 || targetRows != 0 || growthRows != 0 || optionRows != 0 || rewardRows != 1 || rewardTemplate != 3243 || rewardQty != 4 {
		t.Fatalf("destroy commit state gold=%d qty=%d target=%d growth=%d options=%d rewardRows=%d reward=%d x %d", gold, qty, targetRows, growthRows, optionRows, rewardRows, rewardTemplate, rewardQty)
	}
	second, err := s.CommitUpgradeTicketOnce(ctx, commit)
	if err != nil || !second.Replayed || !bytes.Equal(second.Response, response) {
		t.Fatalf("destroy replay replayed=%v err=%v response=%x", second.Replayed, err, second.Response)
	}
	_ = s.db.QueryRow(`SELECT gold FROM wallets WHERE character_id=2`).Scan(&gold)
	_ = s.db.QueryRow(`SELECT quantity FROM stackable_items WHERE character_id=2 AND slot=68`).Scan(&qty)
	_ = s.db.QueryRow(`SELECT quantity FROM stackable_items WHERE character_id=2 AND slot=9`).Scan(&rewardQty)
	if gold != 10000000-676728 || qty != 40 || rewardQty != 4 {
		t.Fatalf("destroy replay double-applied gold=%d qty=%d reward=%d", gold, qty, rewardQty)
	}
}

func TestCommitUpgradeTicketDestroyTargetMultiGrantsMergeInsertRollbackAndReplay(t *testing.T) {
	ctx := context.Background()
	s, err := Open(":memory:", Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	if err := s.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	if err := s.OpenQuests(ctx); err != nil {
		t.Fatal(err)
	}
	if _, err := s.db.Exec(`INSERT INTO wallets(character_id,gold) VALUES(2,10000000)`); err != nil {
		t.Fatal(err)
	}
	if _, err := s.db.Exec(`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES
		(2,3,14,100050240,60,'test:destroy:multi-target'),
		(2,0,10,100100171,50,'test:destroy:multi-blocker')`); err != nil {
		t.Fatal(err)
	}
	if _, err := s.db.Exec(`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,122,3037,200)`); err != nil {
		t.Fatal(err)
	}
	var targetID int64
	if err := s.db.QueryRow(`SELECT id FROM items WHERE character_id=2 AND origin='test:destroy:multi-target'`).Scan(&targetID); err != nil {
		t.Fatal(err)
	}
	state := make([]byte, 212)
	binary.LittleEndian.PutUint16(state[0:2], 14)
	binary.LittleEndian.PutUint32(state[2:6], 100050240)
	binary.LittleEndian.PutUint16(state[11:13], 60)
	state[10] = 12
	if _, err := s.db.Exec(`INSERT INTO item_growth(item_id,character_id,state,updated_at) VALUES(?,2,?,'seed')`, targetID, state); err != nil {
		t.Fatal(err)
	}
	if _, err := s.db.Exec(`INSERT INTO item_random_options(item_id,option_count,type0,type1,type2,value10,value11,value12,value20,value21,value22,source) VALUES(?,1,0,0,0,0,0,0,0,0,0,'seed')`, targetID); err != nil {
		t.Fatal(err)
	}
	response := make([]byte, 64)
	response[0] = 1
	response[12] = 3
	response[13] = 12
	response[19] = 2
	binary.LittleEndian.PutUint16(response[20:22], 122)
	binary.LittleEndian.PutUint32(response[22:26], 3037)
	binary.LittleEndian.PutUint32(response[26:30], 27)
	binary.LittleEndian.PutUint16(response[30:32], 121)
	binary.LittleEndian.PutUint32(response[32:36], 3243)
	binary.LittleEndian.PutUint32(response[36:40], 4)
	hash := bytes.Repeat([]byte{0x55}, 32)
	commit := UpgradeTicketCommit{
		CharacterID: 2, OperationKey: "upgrade-ticket:2:4:5555555555555555", RequestHash: hash, Response: response,
		TargetItemID: targetID, TargetTemplate: 100050240, TargetSpace: 3, TargetSlot: 14,
		TargetBefore: state, TargetAfter: state,
		GoldBefore: 10000000, GoldCost: 676728,
		Stackables:    []StackableDelta{{Slot: 122, Template: 3037, Before: 200, After: 40}},
		DestroyTarget: true,
		StackableGrants: []StackableGrant{
			{Slot: 122, Template: 3037, Before: 40, Quantity: 27, Merge: true},
			{Slot: 10, Template: 3243, Quantity: 4},
		},
	}
	// Second grant targets slot 10 occupied by equipment: the whole transaction
	// must roll back, including the first merge into the consumed slot 122.
	if _, err := s.CommitUpgradeTicketOnce(ctx, commit); err == nil {
		t.Fatal("destroy commit with occupied second grant slot succeeded")
	}
	if _, hit, err := s.LookupItemUseReplay(ctx, 2, commit.OperationKey, hash); err != nil || hit {
		t.Fatalf("failed multi-grant commit wrote replay hit=%v err=%v", hit, err)
	}
	assertRolledBack := func() {
		t.Helper()
		var gold, qty122, qty10, qty121, targetRows, growthRows, optionRows int
		_ = s.db.QueryRow(`SELECT gold FROM wallets WHERE character_id=2`).Scan(&gold)
		_ = s.db.QueryRow(`SELECT quantity FROM stackable_items WHERE character_id=2 AND slot=122`).Scan(&qty122)
		_ = s.db.QueryRow(`SELECT COUNT(*) FROM stackable_items WHERE character_id=2 AND slot=10`).Scan(&qty10)
		_ = s.db.QueryRow(`SELECT COUNT(*) FROM stackable_items WHERE character_id=2 AND slot=121`).Scan(&qty121)
		_ = s.db.QueryRow(`SELECT COUNT(*) FROM items WHERE id=?`, targetID).Scan(&targetRows)
		_ = s.db.QueryRow(`SELECT COUNT(*) FROM item_growth WHERE item_id=?`, targetID).Scan(&growthRows)
		_ = s.db.QueryRow(`SELECT COUNT(*) FROM item_random_options WHERE item_id=?`, targetID).Scan(&optionRows)
		if gold != 10000000 || qty122 != 200 || qty10 != 0 || qty121 != 0 || targetRows != 1 || growthRows != 1 || optionRows != 1 {
			t.Fatalf("rollback state gold=%d qty122=%d qty10=%d qty121=%d target=%d growth=%d options=%d", gold, qty122, qty10, qty121, targetRows, growthRows, optionRows)
		}
	}
	assertRolledBack()
	commit.StackableGrants[1].Slot = 121
	first, err := s.CommitUpgradeTicketOnce(ctx, commit)
	if err != nil || first.Replayed || !bytes.Equal(first.Response, response) {
		t.Fatalf("valid multi-grant destroy commit replayed=%v err=%v response=%x", first.Replayed, err, first.Response)
	}
	verifyAfter := func() {
		t.Helper()
		var gold, qty122, qty121, targetRows, growthRows, optionRows, rewardTemplate, rewardQty int
		_ = s.db.QueryRow(`SELECT gold FROM wallets WHERE character_id=2`).Scan(&gold)
		_ = s.db.QueryRow(`SELECT quantity FROM stackable_items WHERE character_id=2 AND slot=122`).Scan(&qty122)
		_ = s.db.QueryRow(`SELECT quantity FROM stackable_items WHERE character_id=2 AND slot=121`).Scan(&qty121)
		_ = s.db.QueryRow(`SELECT COUNT(*) FROM items WHERE id=?`, targetID).Scan(&targetRows)
		_ = s.db.QueryRow(`SELECT COUNT(*) FROM item_growth WHERE item_id=?`, targetID).Scan(&growthRows)
		_ = s.db.QueryRow(`SELECT COUNT(*) FROM item_random_options WHERE item_id=?`, targetID).Scan(&optionRows)
		_ = s.db.QueryRow(`SELECT template,quantity FROM stackable_items WHERE character_id=2 AND slot=121`).Scan(&rewardTemplate, &rewardQty)
		if gold != 10000000-676728 || qty122 != 67 || qty121 != 4 || rewardTemplate != 3243 || rewardQty != 4 || targetRows != 0 || growthRows != 0 || optionRows != 0 {
			t.Fatalf("multi-grant destroy state gold=%d qty122=%d qty121=%d template=%d qty=%d target=%d growth=%d options=%d", gold, qty122, qty121, rewardTemplate, rewardQty, targetRows, growthRows, optionRows)
		}
	}
	verifyAfter()
	second, err := s.CommitUpgradeTicketOnce(ctx, commit)
	if err != nil || !second.Replayed || !bytes.Equal(second.Response, response) {
		t.Fatalf("multi-grant replay replayed=%v err=%v response=%x", second.Replayed, err, second.Response)
	}
	verifyAfter()
}

func TestCommitUpgradeTicketDestroyTargetGrantReusesEmptiedSlotAndValidation(t *testing.T) {
	ctx := context.Background()
	s, err := Open(":memory:", Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	if err := s.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	if err := s.OpenQuests(ctx); err != nil {
		t.Fatal(err)
	}
	if _, err := s.db.Exec(`INSERT INTO wallets(character_id,gold) VALUES(2,10000000)`); err != nil {
		t.Fatal(err)
	}
	if _, err := s.db.Exec(`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,3,14,100050240,60,'test:destroy:reuse-target')`); err != nil {
		t.Fatal(err)
	}
	if _, err := s.db.Exec(`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,123,3037,1)`); err != nil {
		t.Fatal(err)
	}
	var targetID int64
	if err := s.db.QueryRow(`SELECT id FROM items WHERE character_id=2 AND origin='test:destroy:reuse-target'`).Scan(&targetID); err != nil {
		t.Fatal(err)
	}
	state := make([]byte, 212)
	binary.LittleEndian.PutUint16(state[0:2], 14)
	binary.LittleEndian.PutUint32(state[2:6], 100050240)
	binary.LittleEndian.PutUint16(state[11:13], 60)
	state[10] = 12
	if _, err := s.db.Exec(`INSERT INTO item_growth(item_id,character_id,state,updated_at) VALUES(?,2,?,'seed')`, targetID, state); err != nil {
		t.Fatal(err)
	}
	response := make([]byte, 56)
	response[0] = 1
	response[12] = 3
	response[13] = 12
	response[19] = 1
	binary.LittleEndian.PutUint16(response[20:22], 123)
	binary.LittleEndian.PutUint32(response[22:26], 3037)
	binary.LittleEndian.PutUint32(response[26:30], 27)
	hash := bytes.Repeat([]byte{0x66}, 32)
	commit := UpgradeTicketCommit{
		CharacterID: 2, OperationKey: "upgrade-ticket:2:5:6666666666666666", RequestHash: hash, Response: response,
		TargetItemID: targetID, TargetTemplate: 100050240, TargetSpace: 3, TargetSlot: 14,
		TargetBefore: state, TargetAfter: state,
		GoldBefore: 10000000, GoldCost: 676728,
		Stackables:      []StackableDelta{{Slot: 123, Template: 3037, Before: 1, After: 0}},
		DestroyTarget:   true,
		StackableGrants: []StackableGrant{{Slot: 123, Template: 3037, Quantity: 27}},
	}
	// Insert into a slot whose deduction leaves quantity > 0 is rejected.
	partial := commit
	partial.OperationKey = "upgrade-ticket:2:5:bad-insert-partial"
	partial.Stackables = []StackableDelta{{Slot: 123, Template: 3037, Before: 200, After: 40}}
	if _, err := s.CommitUpgradeTicketOnce(ctx, partial); err == nil || !bytes.Contains([]byte(err.Error()), []byte("conflicts")) {
		t.Fatalf("insert grant on partially consumed slot err=%v, want conflict", err)
	}
	// Merge into a slot whose deduction leaves quantity > 0 must use the exact
	// post-deduction Before and template; mismatch is rejected.
	badMergeBefore := commit
	badMergeBefore.OperationKey = "upgrade-ticket:2:5:bad-merge-before"
	badMergeBefore.Stackables = []StackableDelta{{Slot: 123, Template: 3037, Before: 200, After: 40}}
	badMergeBefore.StackableGrants = []StackableGrant{{Slot: 123, Template: 3037, Before: 41, Quantity: 27, Merge: true}}
	if _, err := s.CommitUpgradeTicketOnce(ctx, badMergeBefore); err == nil || !bytes.Contains([]byte(err.Error()), []byte("conflicts")) {
		t.Fatalf("merge grant wrong Before err=%v, want conflict", err)
	}
	badMergeTemplate := badMergeBefore
	badMergeTemplate.OperationKey = "upgrade-ticket:2:5:bad-merge-template"
	badMergeTemplate.StackableGrants = []StackableGrant{{Slot: 123, Template: 3243, Before: 40, Quantity: 4, Merge: true}}
	if _, err := s.CommitUpgradeTicketOnce(ctx, badMergeTemplate); err == nil || !bytes.Contains([]byte(err.Error()), []byte("conflicts")) {
		t.Fatalf("merge grant wrong template err=%v, want conflict", err)
	}
	badMergeEmpty := badMergeBefore
	badMergeEmpty.OperationKey = "upgrade-ticket:2:5:bad-merge-empty"
	badMergeEmpty.StackableGrants = []StackableGrant{{Slot: 123, Template: 3037, Before: 1, Quantity: 27, Merge: true}}
	if _, err := s.CommitUpgradeTicketOnce(ctx, badMergeEmpty); err == nil || !bytes.Contains([]byte(err.Error()), []byte("conflicts")) {
		t.Fatalf("merge grant on emptied deduction slot err=%v, want conflict", err)
	}
	// Valid: deduction empties slot 123, then insert grant reuses slot 123.
	first, err := s.CommitUpgradeTicketOnce(ctx, commit)
	if err != nil || first.Replayed || !bytes.Equal(first.Response, response) {
		t.Fatalf("reuse emptied slot commit replayed=%v err=%v response=%x", first.Replayed, err, first.Response)
	}
	var gold, template, qty, targetRows int
	_ = s.db.QueryRow(`SELECT gold FROM wallets WHERE character_id=2`).Scan(&gold)
	_ = s.db.QueryRow(`SELECT COUNT(*) FROM items WHERE id=?`, targetID).Scan(&targetRows)
	if err := s.db.QueryRow(`SELECT template,quantity FROM stackable_items WHERE character_id=2 AND slot=123`).Scan(&template, &qty); err != nil {
		t.Fatal(err)
	}
	if gold != 10000000-676728 || targetRows != 0 || template != 3037 || qty != 27 {
		t.Fatalf("reuse emptied slot state gold=%d target=%d slot123=%d x %d", gold, targetRows, template, qty)
	}
	second, err := s.CommitUpgradeTicketOnce(ctx, commit)
	if err != nil || !second.Replayed || !bytes.Equal(second.Response, response) {
		t.Fatalf("reuse emptied slot replay replayed=%v err=%v", second.Replayed, err)
	}
	_ = s.db.QueryRow(`SELECT quantity FROM stackable_items WHERE character_id=2 AND slot=123`).Scan(&qty)
	if qty != 27 {
		t.Fatalf("reuse emptied slot replay doubled grant qty=%d", qty)
	}
}
