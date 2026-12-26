package characters

import (
	"bytes"
	"context"
	"encoding/binary"
	"testing"
)

func newEquipUpgradeStore(t *testing.T) *Store {
	t.Helper()
	s, err := Open(":memory:", Policy{InitialFatigue: 156})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { s.Close() })
	if err := s.OpenGameplay(context.Background()); err != nil {
		t.Fatal(err)
	}
	if err := s.OpenQuests(context.Background()); err != nil {
		t.Fatal(err)
	}
	return s
}

func TestCommitEquipmentUpgradeOncePersistsTemplateStackablesGoldAndReplay(t *testing.T) {
	ctx := context.Background()
	s := newEquipUpgradeStore(t)
	if _, err := s.db.Exec(`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,13,100051198,60,'test:op2135:target')`); err != nil {
		t.Fatal(err)
	}
	var targetID int64
	if err := s.db.QueryRow(`SELECT id FROM items WHERE character_id=2 AND space=0 AND slot=13`).Scan(&targetID); err != nil {
		t.Fatal(err)
	}
	if _, err := s.db.Exec(`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,65,10327283,200),(2,66,10327283,500)`); err != nil {
		t.Fatal(err)
	}
	if _, err := s.db.Exec(`INSERT INTO wallets(character_id,gold) VALUES(2,1000000)`); err != nil {
		t.Fatal(err)
	}
	before := defaultEquipUpgradeTestState(13, 100051198, 60, 0)
	after := append([]byte(nil), before...)
	binary.LittleEndian.PutUint32(after[2:6], 100051204)
	response := []byte{1, 13, 0, 0x04, 0x04, 0x05, 0x06, 0} // slot 13, item 0x06050404 (placeholder checked below)
	binary.LittleEndian.PutUint32(response[3:7], 100051204)
	hash := bytes.Repeat([]byte{0x11}, 32)
	commit := EquipmentUpgradeCommit{
		CharacterID: 2, OperationKey: "equipment-upgrade:2:7:1111111111111111", RequestHash: hash, Response: response,
		TargetItemID: targetID, TargetTemplate: 100051198, ResultTemplate: 100051204, TargetSpace: 0, TargetSlot: 13,
		TargetBefore: before, TargetAfter: after,
		Stackables: []StackableDelta{
			{Slot: 65, Template: 10327283, Before: 200, After: 0},
			{Slot: 66, Template: 10327283, Before: 500, After: 400},
		},
		GoldBefore: 1000000, GoldCost: 200000,
	}
	first, err := s.CommitEquipmentUpgradeOnce(ctx, commit)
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
	var gotTemplate uint32
	var gotState []byte
	stack65, stack66 := -1, -1
	for _, it := range items {
		if it.ID == targetID {
			gotTemplate = it.Template
			gotState = it.State
		}
		if it.ID == 0 && it.Slot == 65 {
			stack65 = int(it.Quantity)
		}
		if it.ID == 0 && it.Slot == 66 {
			stack66 = int(it.Quantity)
		}
	}
	if gotTemplate != 100051204 || len(gotState) != 212 || binary.LittleEndian.Uint32(gotState[2:6]) != 100051204 {
		t.Fatalf("target after commit template=%d state=%x", gotTemplate, gotState)
	}
	if stack65 != -1 || stack66 != 400 {
		t.Fatalf("stack quantity slot65=%d slot66=%d", stack65, stack66)
	}
	if gold, err := s.Gold(ctx, 2); err != nil || gold != 800000 {
		t.Fatalf("gold=%d err=%v", gold, err)
	}
	stored, hit, err := s.LookupItemUseReplay(ctx, 2, commit.OperationKey, hash)
	if err != nil || !hit || !bytes.Equal(stored, response) {
		t.Fatalf("replay lookup hit=%v err=%v stored=%x", hit, err, stored)
	}
	second, err := s.CommitEquipmentUpgradeOnce(ctx, commit)
	if err != nil || !second.Replayed || !bytes.Equal(second.Response, response) {
		t.Fatalf("second commit replayed=%v err=%v response=%x", second.Replayed, err, second.Response)
	}
	if gold, _ := s.Gold(ctx, 2); gold != 800000 {
		t.Fatalf("replay deducted gold again: %d", gold)
	}
	conflict := commit
	conflict.RequestHash = bytes.Repeat([]byte{0x22}, 32)
	if _, err := s.CommitEquipmentUpgradeOnce(ctx, conflict); err == nil {
		t.Fatal("same operation key with different request hash accepted")
	}
}

func TestCommitEquipmentUpgradeOnceRollsBackOnGoldAndStackMismatch(t *testing.T) {
	ctx := context.Background()
	s := newEquipUpgradeStore(t)
	if _, err := s.db.Exec(`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,14,100061081,60,'test:op2135:rollback')`); err != nil {
		t.Fatal(err)
	}
	var targetID int64
	if err := s.db.QueryRow(`SELECT id FROM items WHERE character_id=2 AND space=0 AND slot=14`).Scan(&targetID); err != nil {
		t.Fatal(err)
	}
	if _, err := s.db.Exec(`INSERT INTO stackable_items(character_id,slot,template,quantity) VALUES(2,65,10327283,200),(2,66,10327283,500)`); err != nil {
		t.Fatal(err)
	}
	if _, err := s.db.Exec(`INSERT INTO wallets(character_id,gold) VALUES(2,100)`); err != nil {
		t.Fatal(err)
	}
	before := defaultEquipUpgradeTestState(14, 100061081, 60, 0)
	after := append([]byte(nil), before...)
	binary.LittleEndian.PutUint32(after[2:6], 100061087)
	base := EquipmentUpgradeCommit{
		CharacterID: 2, OperationKey: "equipment-upgrade:2:8:2222222222222222", RequestHash: bytes.Repeat([]byte{0x33}, 32),
		Response:     []byte{1, 14, 0, 0, 0, 0, 0, 0},
		TargetItemID: targetID, TargetTemplate: 100061081, ResultTemplate: 100061087, TargetSpace: 0, TargetSlot: 14,
		TargetBefore: before, TargetAfter: after,
		Stackables: []StackableDelta{
			{Slot: 65, Template: 10327283, Before: 200, After: 0},
			{Slot: 66, Template: 10327283, Before: 500, After: 400},
		},
		GoldBefore: 100, GoldCost: 200,
	}
	if _, err := s.CommitEquipmentUpgradeOnce(ctx, base); err == nil {
		t.Fatal("insufficient gold commit accepted")
	}
	assertEquipUpgradeUnchanged(t, ctx, s, targetID, 14, 100061081, 200, 500, 100)
	if _, hit, err := s.LookupItemUseReplay(ctx, 2, base.OperationKey, base.RequestHash); err != nil || hit {
		t.Fatalf("failed commit left replay row hit=%v err=%v", hit, err)
	}

	// Make the second stack stale; the first stack deduction must roll back.
	base.GoldBefore, base.GoldCost = 1000, 200
	base.Stackables[1].Before = 499
	if _, err := s.CommitEquipmentUpgradeOnce(ctx, base); err == nil {
		t.Fatal("stale stack commit accepted")
	}
	assertEquipUpgradeUnchanged(t, ctx, s, targetID, 14, 100061081, 200, 500, 100)

	// A state byte other than [2:6] may not change.
	badAfter := append([]byte(nil), after...)
	badAfter[50] = 1
	base.Stackables[1].Before = 500
	base.TargetAfter = badAfter
	if _, err := s.CommitEquipmentUpgradeOnce(ctx, base); err == nil {
		t.Fatal("commit changing non-template state byte accepted")
	}
	assertEquipUpgradeUnchanged(t, ctx, s, targetID, 14, 100061081, 200, 500, 100)
}

func TestCommitEquipmentUpgradeOnceChecksExistingGrowthNormalization(t *testing.T) {
	ctx := context.Background()
	s := newEquipUpgradeStore(t)
	if _, err := s.db.Exec(`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,15,100090732,60,'test:op2135:growth')`); err != nil {
		t.Fatal(err)
	}
	var targetID int64
	if err := s.db.QueryRow(`SELECT id FROM items WHERE character_id=2 AND space=0 AND slot=15`).Scan(&targetID); err != nil {
		t.Fatal(err)
	}
	raw := make([]byte, 212)
	// Stale identity fields and a nonzero reserved [6:10] are normalized by the commit.
	binary.LittleEndian.PutUint16(raw[0:2], 99)
	binary.LittleEndian.PutUint32(raw[2:6], 1)
	binary.LittleEndian.PutUint16(raw[11:13], 1)
	binary.LittleEndian.PutUint32(raw[6:10], 0xdeadbeef)
	binary.LittleEndian.PutUint64(raw[167:175], 2900000)
	if _, err := s.db.Exec(`INSERT INTO item_growth(item_id,character_id,state,updated_at) VALUES(?,2,?,'old')`, targetID, raw); err != nil {
		t.Fatal(err)
	}
	before := append([]byte(nil), raw...)
	binary.LittleEndian.PutUint16(before[0:2], 15)
	binary.LittleEndian.PutUint32(before[2:6], 100090732)
	binary.LittleEndian.PutUint16(before[11:13], 60)
	binary.LittleEndian.PutUint32(before[6:10], 0)
	after := append([]byte(nil), before...)
	binary.LittleEndian.PutUint32(after[2:6], 100081088)
	commit := EquipmentUpgradeCommit{
		CharacterID: 2, OperationKey: "equipment-upgrade:2:9:3333333333333333", RequestHash: bytes.Repeat([]byte{0x44}, 32),
		Response:     []byte{1, 15, 0, 0, 0, 0, 0, 0},
		TargetItemID: targetID, TargetTemplate: 100090732, ResultTemplate: 100081088, TargetSpace: 0, TargetSlot: 15,
		TargetBefore: before, TargetAfter: after,
	}
	if _, err := s.CommitEquipmentUpgradeOnce(ctx, commit); err != nil {
		t.Fatalf("commit normalized growth: %v", err)
	}
	items, err := s.Items(ctx, 2)
	if err != nil {
		t.Fatal(err)
	}
	found := false
	for _, it := range items {
		if it.ID == targetID {
			found = true
			if it.Template != 100081088 || len(it.State) != 212 || binary.LittleEndian.Uint32(it.State[2:6]) != 100081088 || binary.LittleEndian.Uint32(it.State[6:10]) != 0 || binary.LittleEndian.Uint64(it.State[167:175]) != 2900000 {
				t.Fatalf("growth after commit template=%d state=%x", it.Template, it.State)
			}
		}
	}
	if !found {
		t.Fatal("target missing after commit")
	}
}

func TestCommitEquipmentUpgradeOnceClearsDomainLordRandomOptions(t *testing.T) {
	ctx := context.Background()
	s := newEquipUpgradeStore(t)
	if _, err := s.db.Exec(`INSERT INTO items(character_id,space,slot,template,durability,origin) VALUES(2,0,16,100090732,60,'test:op2135:clear-options')`); err != nil {
		t.Fatal(err)
	}
	var targetID int64
	if err := s.db.QueryRow(`SELECT id FROM items WHERE character_id=2 AND space=0 AND slot=16`).Scan(&targetID); err != nil {
		t.Fatal(err)
	}
	before := make([]byte, 212)
	binary.LittleEndian.PutUint16(before[0:2], 16)
	binary.LittleEndian.PutUint32(before[2:6], 100090732)
	binary.LittleEndian.PutUint16(before[11:13], 60)
	binary.LittleEndian.PutUint16(before[154:156], 101)
	copy(before[162:166], []byte{80, 80, 80, 80})
	before[166] = 1
	binary.LittleEndian.PutUint64(before[167:175], 2808799)
	if _, err := s.db.Exec(`INSERT INTO item_growth(item_id,character_id,state,updated_at) VALUES(?,2,?,'old')`, targetID, before); err != nil {
		t.Fatal(err)
	}
	if _, err := s.db.Exec(`INSERT INTO item_random_options(item_id,option_count,type0,type1,type2,value10,value11,value12,value20,value21,value22,source) VALUES(?,4,0,0,0,0,0,0,0,0,0,'test')`, targetID); err != nil {
		t.Fatal(err)
	}
	after := append([]byte(nil), before...)
	binary.LittleEndian.PutUint32(after[2:6], 100081088)
	for i := 154; i < 175; i++ {
		after[i] = 0
	}
	commit := EquipmentUpgradeCommit{
		CharacterID: 2, OperationKey: "equipment-upgrade:2:10:4444444444444444", RequestHash: bytes.Repeat([]byte{0x55}, 32),
		Response:     []byte{1, 16, 0, 0, 0, 0, 0, 0},
		TargetItemID: targetID, TargetTemplate: 100090732, ResultTemplate: 100081088, TargetSpace: 0, TargetSlot: 16,
		TargetBefore: before, TargetAfter: after, ClearRandomOptions: true,
	}
	first, err := s.CommitEquipmentUpgradeOnce(ctx, commit)
	if err != nil || first.Replayed {
		t.Fatalf("clear commit replayed=%v err=%v", first.Replayed, err)
	}
	items, err := s.Items(ctx, 2)
	if err != nil {
		t.Fatal(err)
	}
	found := false
	for _, it := range items {
		if it.ID == targetID {
			found = true
			if it.Template != 100081088 || len(it.State) != 212 || binary.LittleEndian.Uint32(it.State[2:6]) != 100081088 || !bytes.Equal(it.State[154:175], make([]byte, 21)) {
				t.Fatalf("cleared growth template=%d state=%x", it.Template, it.State)
			}
		}
	}
	if !found {
		t.Fatal("target missing after clear commit")
	}
	var optionRows int
	if err := s.db.QueryRow(`SELECT COUNT(*) FROM item_random_options WHERE item_id=?`, targetID).Scan(&optionRows); err != nil {
		t.Fatal(err)
	}
	if optionRows != 0 {
		t.Fatalf("item_random_options rows=%d want 0", optionRows)
	}
	second, err := s.CommitEquipmentUpgradeOnce(ctx, commit)
	if err != nil || !second.Replayed {
		t.Fatalf("clear replay replayed=%v err=%v", second.Replayed, err)
	}
	// Without ClearRandomOptions the same option-region change is rejected.
	bad := commit
	bad.OperationKey = "equipment-upgrade:2:11:5555555555555555"
	bad.ClearRandomOptions = false
	if _, err := s.CommitEquipmentUpgradeOnce(ctx, bad); err == nil {
		t.Fatal("commit changing option bytes without ClearRandomOptions accepted")
	}
}

func assertEquipUpgradeUnchanged(t *testing.T, ctx context.Context, s *Store, targetID int64, slot uint16, template uint32, q65, q66 int, gold uint32) {
	t.Helper()
	items, err := s.Items(ctx, 2)
	if err != nil {
		t.Fatal(err)
	}
	gotTemplate := uint32(0)
	got65, got66 := -1, -1
	for _, it := range items {
		if it.ID == targetID {
			if it.Slot != slot {
				t.Fatalf("target slot=%d want %d", it.Slot, slot)
			}
			gotTemplate = it.Template
			if len(it.State) == 212 && binary.LittleEndian.Uint32(it.State[2:6]) != template {
				t.Fatalf("target growth template=%d want %d", binary.LittleEndian.Uint32(it.State[2:6]), template)
			}
		}
		if it.ID == 0 && it.Slot == 65 {
			got65 = int(it.Quantity)
		}
		if it.ID == 0 && it.Slot == 66 {
			got66 = int(it.Quantity)
		}
	}
	if gotTemplate != template || got65 != q65 || got66 != q66 {
		t.Fatalf("after rollback template=%d stack65=%d stack66=%d", gotTemplate, got65, got66)
	}
	if g, err := s.Gold(ctx, 2); err != nil || g != gold {
		t.Fatalf("after rollback gold=%d err=%v want %d", g, err, gold)
	}
}

func defaultEquipUpgradeTestState(slot uint16, template uint32, durability uint16, experience uint64) []byte {
	state := make([]byte, 212)
	binary.LittleEndian.PutUint16(state[0:2], slot)
	binary.LittleEndian.PutUint32(state[2:6], template)
	binary.LittleEndian.PutUint16(state[11:13], durability)
	binary.LittleEndian.PutUint64(state[167:175], experience)
	return state
}
