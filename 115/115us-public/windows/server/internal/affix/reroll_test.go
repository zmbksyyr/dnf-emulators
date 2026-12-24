package affix

import (
	"context"
	"dfolan/internal/crystal"
	"encoding/binary"
	"errors"
	"fmt"
	"reflect"
	"testing"
)

func familyKeys(t *testing.T, position, family string) []uint32 {
	t.Helper()
	pool := mustInitPool(t)
	positionPool, ok := pool.Pool(position)
	if !ok {
		t.Fatalf("no position %q", position)
	}
	var out []uint32
	for _, candidate := range positionPool.Families {
		if candidate.Family != family {
			continue
		}
		for _, key := range candidate.Keys {
			if key.Weight > 0 {
				out = append(out, uint32(key.Key))
			}
		}
	}
	if len(out) < 2 {
		t.Fatalf("family %q has %d rollable keys, need at least 2", family, len(out))
	}
	return out
}

func familySet(t *testing.T, position, family string) map[uint32]bool {
	t.Helper()
	keys := familyKeys(t, position, family)
	out := make(map[uint32]bool, len(keys))
	for _, key := range keys {
		out[key] = true
	}
	return out
}

// slotBytes returns the raw id/value bytes of one slot so tests can assert
// byte-for-byte preservation rather than just struct equality.
func slotBytes(record *[recordSize]byte, i int) (id, value [2]byte) {
	copy(id[:], record[idOffset+i*2:idOffset+i*2+2])
	copy(value[:], record[valueOffset+i*2:valueOffset+i*2+2])
	return id, value
}

// 锁定 0/1/2/3 各跑一遍：锁定槽 id/value 完全不变，其余槽换 key、Value=0，
// 四槽 key 不重复。
func TestRerollLockPreservesSlot(t *testing.T) {
	pool := mustInitPool(t)
	position := "jacket"
	positionPool, ok := pool.Pool(position)
	if !ok {
		t.Fatalf("no position %q", position)
	}
	allowed := make(map[uint32]bool)
	for _, key := range positionPool.Rollable() {
		allowed[uint32(key.Key)] = true
	}

	current, err := Roll(0xA11CE, position, SlotCount)
	if err != nil {
		t.Fatalf("Roll: %v", err)
	}
	for i := range current {
		current[i].Value = uint32(0x100 + i)
	}

	for _, lockIndex := range []int{0, 1, 2, 3} {
		t.Run(fmt.Sprintf("lock%d", lockIndex), func(t *testing.T) {
			before := append([]Slot(nil), current...)
			got, err := Reroll(0xBEEF, position, before, lockIndex, 0)
			if err != nil {
				t.Fatalf("Reroll: %v", err)
			}
			if len(got) != SlotCount {
				t.Fatalf("len = %d, want %d", len(got), SlotCount)
			}
			if got[lockIndex] != before[lockIndex] {
				t.Fatalf("locked slot %d changed: %+v -> %+v", lockIndex, before[lockIndex], got[lockIndex])
			}
			seen := make(map[uint32]bool, SlotCount)
			for i, slot := range got {
				if !allowed[slot.Key] {
					t.Fatalf("slot %d key %d is not rollable for %q", i, slot.Key, position)
				}
				if seen[slot.Key] {
					t.Fatalf("duplicate key %d in %+v", slot.Key, got)
				}
				seen[slot.Key] = true
				if i == lockIndex {
					continue
				}
				if slot.Key == before[i].Key {
					t.Fatalf("slot %d key did not change: %d", i, slot.Key)
				}
				if slot.Value != 0 {
					t.Fatalf("slot %d value = %d, want 0", i, slot.Value)
				}
			}
		})
	}
}

// 同 seed 同输入必得同结果；不涉及全局随机源。Reroll 与 RerollSlot 都验证。
func TestRerollDeterministic(t *testing.T) {
	mustInitPool(t)
	current, err := Roll(7, "jacket", SlotCount)
	if err != nil {
		t.Fatalf("Roll: %v", err)
	}

	first, err := Reroll(99, "jacket", current, 1, 0)
	if err != nil {
		t.Fatalf("Reroll: %v", err)
	}
	for i := 0; i < 100; i++ {
		next, err := Reroll(99, "jacket", current, 1, 0)
		if err != nil {
			t.Fatalf("Reroll repeat %d: %v", i, err)
		}
		if !reflect.DeepEqual(first, next) {
			t.Fatalf("Reroll is not deterministic: %+v != %+v", first, next)
		}
	}

	seeded := []Slot{
		{Key: 44012, Value: 7},
		{Key: 40001},
		{Key: 40008},
		{Key: 40005},
	}
	slotFirst, err := RerollSlot(99, "jacket", seeded, 0, "damage", 0)
	if err != nil {
		t.Fatalf("RerollSlot: %v", err)
	}
	for i := 0; i < 100; i++ {
		next, err := RerollSlot(99, "jacket", seeded, 0, "damage", 0)
		if err != nil {
			t.Fatalf("RerollSlot repeat %d: %v", i, err)
		}
		if !reflect.DeepEqual(slotFirst, next) {
			t.Fatalf("RerollSlot is not deterministic: %+v != %+v", slotFirst, next)
		}
	}

	distinct := map[uint32]struct{}{}
	for seed := uint64(1); seed <= 20; seed++ {
		got, err := RerollSlot(seed, "jacket", seeded, 0, "", 0)
		if err != nil {
			t.Fatalf("RerollSlot seed %d: %v", seed, err)
		}
		distinct[got[0].Key] = struct{}{}
	}
	if len(distinct) < 2 {
		t.Fatalf("20 different seeds produced only %d distinct keys", len(distinct))
	}
}

// 单槽定向：只有目标槽变化，其余 3 槽逐字节不变；目标槽 key 在指定族内；
// 四槽无重复 key；181B 中 +127..142 以外的字节不变。
func TestRerollSlotOnlyTouchesTarget(t *testing.T) {
	mustInitPool(t)
	const position = "jacket"
	const slotIndex = 0
	const family = "damage"

	record := nativeRecord(t)
	seeded := []Slot{
		{Key: 44012, Value: 7},
		{Key: 40001, Value: 11},
		{Key: 40008, Value: 12},
		{Key: 40005, Value: 13},
	}
	if err := Apply(record, seeded); err != nil {
		t.Fatalf("Apply seed: %v", err)
	}
	before := *record
	beforeSlots := ReadSlots(record)

	slots, err := RerollSlot(0x5EED, position, beforeSlots, slotIndex, family, 0)
	if err != nil {
		t.Fatalf("RerollSlot: %v", err)
	}
	for i := range slots {
		if i == slotIndex {
			continue
		}
		if slots[i] != beforeSlots[i] {
			t.Fatalf("slot %d changed: %+v -> %+v", i, beforeSlots[i], slots[i])
		}
	}
	if slots[slotIndex].Key == beforeSlots[slotIndex].Key {
		t.Fatalf("target slot %d did not change: %d", slotIndex, slots[slotIndex].Key)
	}
	if slots[slotIndex].Value != 0 {
		t.Fatalf("target slot %d value = %d, want 0", slotIndex, slots[slotIndex].Value)
	}
	inFamily := familySet(t, position, family)
	if !inFamily[slots[slotIndex].Key] {
		t.Fatalf("target slot key %d is not in family %q (%v)", slots[slotIndex].Key, family, inFamily)
	}
	seen := make(map[uint32]bool, SlotCount)
	for i, slot := range slots {
		if seen[slot.Key] {
			t.Fatalf("duplicate key %d in %+v", slot.Key, slots)
		}
		seen[slot.Key] = true
		if i == slotIndex {
			continue
		}
		if slot.Key != beforeSlots[i].Key || slot.Value != beforeSlots[i].Value {
			t.Fatalf("non-target slot %d changed: %+v -> %+v", i, beforeSlots[i], slot)
		}
	}

	if err := Apply(record, slots); err != nil {
		t.Fatalf("Apply: %v", err)
	}
	for i := 0; i < SlotCount; i++ {
		if i == slotIndex {
			continue
		}
		wantID, wantValue := slotBytes(&before, i)
		gotID, gotValue := slotBytes(record, i)
		if gotID != wantID || gotValue != wantValue {
			t.Fatalf("slot %d bytes changed: id %v->%v value %v->%v", i, wantID, gotID, wantValue, gotValue)
		}
	}
	for i := range record {
		if i >= idOffset && i < trailerEnd {
			continue
		}
		if record[i] != before[i] {
			t.Fatalf("byte +%d changed outside +127..142: %#x -> %#x", i, before[i], record[i])
		}
	}
	t.Logf("rerolled slot %d: %d -> %d (family %q)", slotIndex, beforeSlots[slotIndex].Key, slots[slotIndex].Key, family)
}

// 族内可用 key 已被其余 3 槽占满：返回 ErrNoRerollCandidate，记录一字不动，
// 且不触发扣费。
func TestRerollSlotFamilyExhausted(t *testing.T) {
	mustInitPool(t)
	const position = "jacket"
	const family = "damage"
	keys := familyKeys(t, position, family)
	if len(keys) > SlotCount-1 {
		// 本用例要求该族 key 恰好能被其余 3 槽占满。
		t.Fatalf("family %q has %d keys, expected <= %d", family, len(keys), SlotCount-1)
	}

	record := nativeRecord(t)
	seeded := []Slot{
		{Key: keys[0], Value: 7},
		{Key: keys[1], Value: 11},
		{Key: keys[2], Value: 12},
		{Key: 40001, Value: 13},
	}
	if err := Apply(record, seeded); err != nil {
		t.Fatalf("Apply seed: %v", err)
	}
	before := *record

	chargeCalls := 0
	charge := func(ctx context.Context, account int64, template, amount uint32) error {
		chargeCalls++
		return nil
	}
	if _, err := RerollAndApply(context.Background(), charge, 1, 0x5EED, position, family, record, 0, 0); !errors.Is(err, ErrNoRerollCandidate) {
		t.Fatalf("err = %v, want ErrNoRerollCandidate", err)
	}
	if chargeCalls != 0 {
		t.Fatalf("fee charged %d times on a failed reroll, want 0", chargeCalls)
	}
	for i := range before {
		if record[i] != before[i] {
			t.Fatalf("byte +%d changed after a failed reroll: %#x -> %#x", i, before[i], record[i])
		}
	}
	t.Logf("family %q exhausted by slots 1..3: %v", family, keys)
}

// 扣费按 family 是否为空区分：整池 8，族定向 16；扣费失败时 181 字节逐一不变。
func TestRerollAndApplyChargesBeforeWrite(t *testing.T) {
	mustInitPool(t)
	const position = "jacket"

	newRecord := func(t *testing.T) *[recordSize]byte {
		t.Helper()
		record := nativeRecord(t)
		seeded := []Slot{
			{Key: 44012, Value: 7},
			{Key: 40001},
			{Key: 40008},
			{Key: 40005},
		}
		if err := Apply(record, seeded); err != nil {
			t.Fatalf("Apply seed: %v", err)
		}
		return record
	}

	var calls int
	var gotTemplate, gotAmount uint32
	insufficient := func(ctx context.Context, account int64, template, amount uint32) error {
		calls++
		gotTemplate, gotAmount = template, amount
		return crystal.ErrInsufficient
	}
	success := func(ctx context.Context, account int64, template, amount uint32) error {
		calls++
		gotTemplate, gotAmount = template, amount
		return nil
	}

	cases := []struct {
		name   string
		family string
		cost   uint32
	}{
		{"whole pool", "", RerollCost},
		{"family directed", "damage", FamilyRerollCost},
	}
	for _, tc := range cases {
		t.Run(tc.name+" failure", func(t *testing.T) {
			record := newRecord(t)
			before := *record
			calls, gotTemplate, gotAmount = 0, 0, 0
			if _, err := RerollAndApply(context.Background(), insufficient, 1, 123, position, tc.family, record, 0, 0); !errors.Is(err, crystal.ErrInsufficient) {
				t.Fatalf("err = %v, want ErrInsufficient", err)
			}
			if calls != 1 {
				t.Fatalf("charge calls = %d, want 1", calls)
			}
			if gotTemplate != RerollTier3 || gotAmount != tc.cost {
				t.Fatalf("fee = template %d amount %d, want %d/%d", gotTemplate, gotAmount, RerollTier3, tc.cost)
			}
			for i := range before {
				if record[i] != before[i] {
					t.Fatalf("byte +%d changed after a failed fee: %#x -> %#x", i, before[i], record[i])
				}
			}
		})

		t.Run(tc.name+" success", func(t *testing.T) {
			record := newRecord(t)
			before := *record
			calls, gotTemplate, gotAmount = 0, 0, 0
			slots, err := RerollAndApply(context.Background(), success, 1, 456, position, tc.family, record, 0, 0)
			if err != nil {
				t.Fatalf("RerollAndApply: %v", err)
			}
			if calls != 1 {
				t.Fatalf("charge calls = %d, want 1", calls)
			}
			if gotTemplate != RerollTier3 || gotAmount != tc.cost {
				t.Fatalf("fee = template %d amount %d, want %d/%d", gotTemplate, gotAmount, RerollTier3, tc.cost)
			}
			if *record == before {
				t.Fatal("record was not written after a successful fee")
			}
			if got := ReadSlots(record); !reflect.DeepEqual(got, slots) {
				t.Fatalf("record slots = %+v, want %+v", got, slots)
			}
			if tc.family != "" {
				inFamily := familySet(t, position, tc.family)
				if !inFamily[slots[0].Key] {
					t.Fatalf("slot 0 key %d is not in family %q", slots[0].Key, tc.family)
				}
			}
			t.Logf("%s: charged %d T3, slot0 %d -> %d", tc.name, tc.cost, ReadSlots(&before)[0].Key, slots[0].Key)
		})
	}

	// 确认 slotBytes 辅助与 Apply 的写入区间一致（+127..142）。
	record := newRecord(t)
	before := *record
	if err := Apply(record, []Slot{{Key: 44018}, {Key: 40001}, {Key: 40008}, {Key: 40005}}); err != nil {
		t.Fatalf("Apply: %v", err)
	}
	id, _ := slotBytes(record, 0)
	if binary.LittleEndian.Uint16(id[:]) != 44018 {
		t.Fatalf("slotBytes id = %d, want 44018", binary.LittleEndian.Uint16(id[:]))
	}
	if record[trailerEnd-1] != before[trailerEnd-1] {
		t.Fatal("byte +142 changed unexpectedly")
	}
}
