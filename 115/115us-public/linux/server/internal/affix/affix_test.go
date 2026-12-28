package affix

import (
	"dfolan/internal/catalog"
	"encoding/binary"
	"encoding/hex"
	"fmt"
	"sort"
	"testing"
)

// nativeRecordHex is a real 181-byte equipment record lifted from the live
// capture in internal/game/protocol/testdata/native_equipment_record.json
// (payload without the 5-byte wire prefix).
const nativeRecordHex = "" +
	"0900224e00000000000000190000000000000000000000000000000000000000" +
	"0000000000000000000000000000000000000000000000000000000000000000" +
	"0000000000000000000000000000000000000000000000000000000000000000" +
	"0000000000000000000000000000000000000000000000000000000000000000" +
	"0000000000000000000000000000000000000000000000000000000000000000" +
	"000000000000000000000000000000000000000000"

func nativeRecord(t *testing.T) *[181]byte {
	t.Helper()
	raw, err := hex.DecodeString(nativeRecordHex)
	if err != nil {
		t.Fatalf("decode native record: %v", err)
	}
	if len(raw) != 181 {
		t.Fatalf("native record length = %d, want 181", len(raw))
	}
	var record [181]byte
	copy(record[:], raw)
	return &record
}

func mustInitPool(t *testing.T) *catalog.AffixPool {
	t.Helper()
	pool, err := catalog.LoadAffixPool("../../configs/affix_pool_by_position.json")
	if err != nil {
		t.Fatalf("LoadAffixPool: %v", err)
	}
	if err := Init(pool); err != nil {
		t.Fatalf("Init: %v", err)
	}
	return pool
}

// 1. 默认 off：Apply 只改 +127..134 的 8 字节；+135..142 在新布局下是
// id5/id6、+139 掩码与 qword 前段，必须逐字节保留。显式 zero 才写 value 区。
func TestApplyTouchesOnlySlotRegion(t *testing.T) {
	ResetValueMode()
	t.Cleanup(ResetValueMode)
	slots := []Slot{
		{Key: 0x1234, Value: 0x5678},
		{Key: 0x2345, Value: 0x6789},
		{Key: 0x3456, Value: 0x789A},
		{Key: 0x4567, Value: 0x89AB},
	}

	t.Run("off preserves +135..142", func(t *testing.T) {
		record := nativeRecord(t)
		// 预置非零值，证明 off 不清掩码、不清 id5/id6。
		record[135], record[136] = 0x11, 0x22
		record[137], record[138] = 0x33, 0x44
		record[139] = 0x0F
		record[140], record[141], record[142] = 0xAA, 0xBB, 0xCC
		before := *record
		if err := Apply(record, slots); err != nil {
			t.Fatalf("Apply: %v", err)
		}
		changed := 0
		for i := 0; i < len(record); i++ {
			if record[i] == before[i] {
				continue
			}
			changed++
			if i < 127 || i > 134 {
				t.Fatalf("byte +%d changed outside +127..134 under off: %#x -> %#x", i, before[i], record[i])
			}
		}
		if changed != 8 {
			t.Fatalf("changed bytes = %d, want 8 (+127..134)", changed)
		}
		for i := 135; i <= 142; i++ {
			if record[i] != before[i] {
				t.Fatalf("byte +%d must be preserved under off: %#x -> %#x", i, before[i], record[i])
			}
		}
		if got := ReadSlots(record); got[0].Key != 0x1234 || got[3].Key != 0x4567 {
			t.Fatalf("ids not written: %+v", got)
		}
	})

	t.Run("zero writes value region", func(t *testing.T) {
		if err := SetValueMode(ValueZero, nil); err != nil {
			t.Fatal(err)
		}
		t.Cleanup(ResetValueMode)
		record := nativeRecord(t)
		before := *record
		if err := Apply(record, slots); err != nil {
			t.Fatalf("Apply: %v", err)
		}
		changed := 0
		for i := 0; i < len(record); i++ {
			if record[i] == before[i] {
				continue
			}
			changed++
			if i < 127 || i > 142 {
				t.Fatalf("byte +%d changed outside +127..142: %#x -> %#x", i, before[i], record[i])
			}
		}
		if changed != 16 {
			t.Fatalf("changed bytes = %d, want 16 (+127..142)", changed)
		}
	})
}

// 2. +143..147 的 5B 头必须原样保留。
func TestApplyPreservesTrailer(t *testing.T) {
	record := nativeRecord(t)
	sentinel := [5]byte{0xA1, 0xB2, 0xC3, 0xD4, 0xE5}
	copy(record[143:148], sentinel[:])
	if err := Apply(record, []Slot{{Key: 44012, Value: 1234}}); err != nil {
		t.Fatalf("Apply: %v", err)
	}
	for i := 0; i < 5; i++ {
		if record[143+i] != sentinel[i] {
			t.Fatalf("trailer byte +%d = %#x, want %#x", 143+i, record[143+i], sentinel[i])
		}
	}
}

// 2b. off 下单槽重铸写入只改 id 对：+139 掩码与 +135..138 / +140..142 原样保留。
// 这条是 key 重铸（8/16 T3）不再「白扣」的回归断言。
func TestWriteSlotUnderOffPreservesMask(t *testing.T) {
	ResetValueMode()
	t.Cleanup(ResetValueMode)
	for slotIndex := 0; slotIndex < SlotCount; slotIndex++ {
		record := nativeRecord(t)
		record[135], record[136] = 0x11, 0x22
		record[137], record[138] = 0x33, 0x44
		record[139] = 0x0F
		record[140], record[141], record[142] = 0xAA, 0xBB, 0xCC
		before := *record
		key := uint32(0x5000 + slotIndex)
		if err := WriteSlot(record, slotIndex, Slot{Key: key}); err != nil {
			t.Fatalf("WriteSlot(%d): %v", slotIndex, err)
		}
		if got := binary.LittleEndian.Uint16(record[idOffset+slotIndex*2:]); uint32(got) != key {
			t.Fatalf("slot %d id = %#x, want %#x", slotIndex, got, key)
		}
		for i := 135; i <= 142; i++ {
			if record[i] != before[i] {
				t.Fatalf("slot %d wrote +%d: %#x -> %#x (mask/id5/id6/qword must be preserved)", slotIndex, i, before[i], record[i])
			}
		}
	}
}

// Apply 的区间检查必须先于写入：非法输入不得留下部分写入。
func TestApplyRejectsInvalidBeforeWrite(t *testing.T) {
	record := nativeRecord(t)
	before := *record
	cases := []struct {
		name  string
		slots []Slot
	}{
		{"too many slots", []Slot{{1, 1}, {2, 2}, {3, 3}, {4, 4}, {5, 5}}},
		{"zero id", []Slot{{0, 1}}},
		{"id overflow", []Slot{{0x10000, 1}}},
		{"value overflow", []Slot{{1, 0x10000}}},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			if err := Apply(record, tc.slots); err == nil {
				t.Fatal("Apply must reject invalid slots")
			}
			if *record != before {
				t.Fatal("invalid input must not partially write the record")
			}
		})
	}
}

func rollSignature(slots []Slot) string {
	return fmt.Sprint(slots)
}

// 3. 同 seed 100 次完全一致；不同 seed 至少 3 种结果。
func TestRollDeterministic(t *testing.T) {
	mustInitPool(t)
	first, err := Roll(20261109, "jacket", 4)
	if err != nil {
		t.Fatalf("Roll: %v", err)
	}
	want := rollSignature(first)
	for i := 0; i < 100; i++ {
		got, err := Roll(20261109, "jacket", 4)
		if err != nil {
			t.Fatalf("Roll #%d: %v", i, err)
		}
		if rollSignature(got) != want {
			t.Fatalf("same seed diverged at run %d: %v != %v", i, got, first)
		}
	}

	distinct := map[string]struct{}{}
	for seed := uint64(1); seed <= 20; seed++ {
		slots, err := Roll(seed, "jacket", 4)
		if err != nil {
			t.Fatalf("Roll seed %d: %v", seed, err)
		}
		distinct[rollSignature(slots)] = struct{}{}
	}
	if len(distinct) < 3 {
		t.Fatalf("different seeds produced only %d distinct results, want >= 3", len(distinct))
	}
	t.Logf("same seed stable over 100 runs: %v", first)
	t.Logf("20 different seeds produced %d distinct results", len(distinct))
}

// 4. 分布测试：10 万次 x 4 槽，每族实际命中率与配置权重偏差 < 5%。
func TestRollDistribution(t *testing.T) {
	pool := mustInitPool(t)
	const position = "jacket"
	const iterations = 100000

	built, ok := pool.Pool(position)
	if !ok {
		t.Fatalf("position %q missing", position)
	}
	keyFamily := map[uint16]string{}
	familyWeight := map[string]int64{}
	for _, family := range built.Families {
		var sum int64
		for _, key := range family.Keys {
			keyFamily[key.Key] = family.Family
			sum += key.Weight
		}
		familyWeight[family.Family] = sum
	}

	counts := map[string]int{}
	totalSlots := 0
	for i := 0; i < iterations; i++ {
		slots, err := Roll(uint64(i+1), position, 4)
		if err != nil {
			t.Fatalf("Roll #%d: %v", i, err)
		}
		for _, slot := range slots {
			family, ok := keyFamily[uint16(slot.Key)]
			if !ok {
				t.Fatalf("rolled key %d has no family", slot.Key)
			}
			counts[family]++
			totalSlots++
		}
	}

	families := make([]string, 0, len(familyWeight))
	for family := range familyWeight {
		families = append(families, family)
	}
	sort.Strings(families)

	t.Logf("position=%s iterations=%d slots=%d", position, iterations, totalSlots)
	t.Logf("%-34s %8s %10s %10s %10s", "family", "weight", "expected", "actual", "dev")
	for _, family := range families {
		weight := familyWeight[family]
		expected := float64(weight) / 10000
		actual := float64(counts[family]) / float64(totalSlots)
		dev := 0.0
		if expected > 0 {
			dev = absFloat(actual-expected) / expected
		}
		t.Logf("%-34s %8d %9.4f%% %9.4f%% %9.4f%%", family, weight, expected*100, actual*100, dev*100)
		if expected == 0 {
			if counts[family] != 0 {
				t.Fatalf("zero-weight family %q was rolled %d times", family, counts[family])
			}
			continue
		}
		if dev >= 0.05 {
			t.Fatalf("family %q deviation %.4f%% >= 5%%", family, dev*100)
		}
	}
}

// 5. 4 槽内 key 不重复。
func TestRollNoDuplicateKeys(t *testing.T) {
	mustInitPool(t)
	for seed := uint64(1); seed <= 2000; seed++ {
		slots, err := Roll(seed, "ring", 4)
		if err != nil {
			t.Fatalf("Roll seed %d: %v", seed, err)
		}
		seen := map[uint32]struct{}{}
		for _, slot := range slots {
			if _, dup := seen[slot.Key]; dup {
				t.Fatalf("seed %d produced duplicate key %d in %v", seed, slot.Key, slots)
			}
			seen[slot.Key] = struct{}{}
		}
		if len(seen) != 4 {
			t.Fatalf("seed %d produced %d unique keys, want 4", seed, len(seen))
		}
	}
}

// 12 部位枚举全部可抽，n=1..4 均不报错（n=1 为单槽重铸铺路）。
func TestRollAllPositions(t *testing.T) {
	mustInitPool(t)
	for _, position := range catalog.AffixPositions {
		for n := 1; n <= SlotCount; n++ {
			slots, err := Roll(7, position, n)
			if err != nil {
				t.Fatalf("Roll(%s, n=%d): %v", position, n, err)
			}
			if len(slots) != n {
				t.Fatalf("Roll(%s, n=%d) returned %d slots", position, n, len(slots))
			}
		}
	}
}

func absFloat(v float64) float64 {
	if v < 0 {
		return -v
	}
	return v
}
