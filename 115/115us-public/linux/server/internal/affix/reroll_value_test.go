package affix

import (
	"context"
	"os"
	"path/filepath"
	"testing"
)

const valueTierTableBody = `{"version":2,"rarities":{"6":{"min":30,"max":40,"tiers":[
	{"min":30,"max":36,"weight":7600},
	{"min":37,"max":38,"weight":1600},
	{"min":39,"max":39,"weight":500},
	{"min":40,"max":40,"weight":300}]}}}`

func initLevelTable(t *testing.T) {
	t.Helper()
	path := filepath.Join(t.TempDir(), "affix_value_levels.json")
	if err := os.WriteFile(path, []byte(valueTierTableBody), 0o644); err != nil {
		t.Fatal(err)
	}
	table, err := LoadValueLevelTable(path)
	if err != nil {
		t.Fatal(err)
	}
	if err := SetValueMode(ValueLevel, table); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(ResetValueMode)
}

// D-1 回归：key 重铸在 level 模式下必须把抽到的 value 写回，不能再写 0。
func TestRerollSlotWritesAssignedValue(t *testing.T) {
	ResetValueMode()
	mustInitPool(t)
	initLevelTable(t)
	seeded := []Slot{
		{Key: 44012, Value: 7},
		{Key: 40001, Value: 11},
		{Key: 40008, Value: 12},
		{Key: 40005, Value: 13},
	}
	slots, err := RerollSlot(0x5EED, "jacket", seeded, 0, "", 6)
	if err != nil {
		t.Fatalf("RerollSlot: %v", err)
	}
	if slots[0].Value < 30 || slots[0].Value > 40 {
		t.Fatalf("target value = %d, want a level value in [30,40]", slots[0].Value)
	}
	for i := 1; i < SlotCount; i++ {
		if slots[i] != seeded[i] {
			t.Fatalf("non-target slot %d changed: %+v -> %+v", i, seeded[i], slots[i])
		}
	}
}

// 只洗 value：key 原样保留，四槽 key 不变。
func TestRerollValueKeepsKeys(t *testing.T) {
	ResetValueMode()
	initLevelTable(t)
	current := []Slot{
		{Key: 44012, Value: 7},
		{Key: 40001, Value: 11},
		{Key: 40008, Value: 12},
		{Key: 40005, Value: 13},
	}
	out, top, err := RerollValue(42, current, 1, 6, 0)
	if err != nil {
		t.Fatalf("RerollValue: %v", err)
	}
	if top {
		t.Fatalf("pity 0 should not force the top tier")
	}
	for i := range current {
		if out[i].Key != current[i].Key {
			t.Fatalf("slot %d key changed: %d -> %d", i, current[i].Key, out[i].Key)
		}
	}
	if out[1].Value < 30 || out[1].Value > 40 {
		t.Fatalf("value = %d, want [30,40]", out[1].Value)
	}
	for i := range current {
		if i != 1 && out[i].Value != current[i].Value {
			t.Fatalf("slot %d value changed: %d -> %d", i, current[i].Value, out[i].Value)
		}
	}
}

// 保底：第 120 次（pity=119）必中顶档，返回 top=true 且值 = 40。
func TestRerollValuePityForcesTop(t *testing.T) {
	ResetValueMode()
	initLevelTable(t)
	current := []Slot{{Key: 44012}, {Key: 40001}, {Key: 40008}, {Key: 40005}}
	out, top, err := RerollValue(999, current, 2, 6, ValuePityThreshold-1)
	if err != nil {
		t.Fatalf("RerollValue: %v", err)
	}
	if !top || out[2].Value != 40 {
		t.Fatalf("pity forced top: top=%v value=%d, want true/40", top, out[2].Value)
	}
	if out[2].Key != current[2].Key {
		t.Fatalf("key changed under forced top: %d -> %d", current[2].Key, out[2].Key)
	}
}

func TestRerollValueRequiresLevelMode(t *testing.T) {
	ResetValueMode()
	current := []Slot{{Key: 44012}, {Key: 40001}, {Key: 40008}, {Key: 40005}}
	if _, _, err := RerollValue(1, current, 0, 6, 0); err == nil {
		t.Fatal("value reroll in zero mode must fail instead of writing 0")
	}
}

func TestRerollValueAndApplyChargesOnce(t *testing.T) {
	ResetValueMode()
	initLevelTable(t)
	record := nativeRecord(t)
	current := []Slot{{Key: 44012, Value: 7}, {Key: 40001, Value: 11}, {Key: 40008, Value: 12}, {Key: 40005, Value: 13}}
	if err := Apply(record, current); err != nil {
		t.Fatal(err)
	}
	before := *record
	calls, gotTemplate, gotAmount := 0, uint32(0), uint32(0)
	charge := func(ctx context.Context, account int64, template, amount uint32) error {
		calls++
		gotTemplate, gotAmount = template, amount
		return nil
	}
	slots, top, err := RerollValueAndApply(context.Background(), charge, 1, 7, record, 1, 6, 0)
	if err != nil {
		t.Fatalf("RerollValueAndApply: %v", err)
	}
	if top {
		t.Fatal("pity 0 should not force the top tier")
	}
	if calls != 1 || gotTemplate != RerollTier3 || gotAmount != ValueRerollCost {
		t.Fatalf("charge = %d x template %d amount %d, want 1 x %d x %d", calls, gotTemplate, gotAmount, RerollTier3, ValueRerollCost)
	}
	if slots[1].Key != current[1].Key {
		t.Fatalf("key changed: %d -> %d", current[1].Key, slots[1].Key)
	}
	if got := ReadSlots(record); got[1] != slots[1] {
		t.Fatalf("record slot 1 = %+v, want %+v", got[1], slots[1])
	}
	if record[0] != before[0] || record[126] != before[126] || record[143] != before[143] {
		t.Fatal("bytes outside the slot region changed")
	}

	// 扣费失败时记录必须逐字节不变。
	record2 := before
	failing := func(ctx context.Context, account int64, template, amount uint32) error {
		return context.Canceled
	}
	if _, _, err := RerollValueAndApply(context.Background(), failing, 1, 7, &record2, 1, 6, 0); err == nil {
		t.Fatal("charge error must be returned")
	}
	if record2 != before {
		t.Fatal("record changed after a failed charge")
	}
}
