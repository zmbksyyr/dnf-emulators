// Package affix implements the 4-slot affix roll and the 181-byte equipment
// record encoder for the newrandomoption pool.
//
// Slot region (see 数值平衡/02_装备词缀池.md §2):
//
//	+127..134  4 × u16 option id   (little endian, contiguous)
//	+135..142  4 × u16 option value(little endian, same order as ids)
//	+143..147  5-byte native trailer, read-only for the server
//
// Apply never writes outside +127..142; the trailer and everything from +148
// is preserved byte for byte.
package affix

import (
	"dfolan/internal/catalog"
	"encoding/binary"
	"errors"
	"fmt"
	"sort"
	"sync"
)

// Slot is one affix entry. Values are carried as uint32 so Apply can reject
// values that do not fit the on-disk u16 before touching the record.
type Slot struct {
	Key   uint32
	Value uint32
}

const (
	// SlotCount is the native 4-slot capacity of a 181-byte equipment record.
	SlotCount = 4

	idOffset    = 127
	valueOffset = 135
	trailerEnd  = 143 // +143..147 must not be written
	recordSize  = 181
)

var (
	// ErrNotInitialized is returned when Roll is called before Init.
	ErrNotInitialized = errors.New("affix: pool not initialized")
	// ErrPoolUnavailable means the pool exists but cannot serve the requested
	// position (unknown position, too few keys, or zero weight). The drop side
	// reports this separately from a failed draw so operators can tell a broken
	// pool from a generation error.
	ErrPoolUnavailable = errors.New("affix: pool unavailable for position")

	mu     sync.RWMutex
	active *catalog.AffixPool
)

// Init installs the affix pool used by Roll. The server bootstrap must call it
// once after loading configs/affix_pool_by_position.json. A pool that is not
// ready is rejected so a half-filled config cannot silently roll.
func Init(pool *catalog.AffixPool) error {
	if pool == nil {
		return errors.New("affix: nil pool")
	}
	if !pool.Ready() {
		return fmt.Errorf("affix: pool not ready: %s", pool.NotReadyReason)
	}
	mu.Lock()
	active = pool
	mu.Unlock()
	return nil
}

// Reset clears the installed pool. It exists for tests.
func Reset() {
	mu.Lock()
	active = nil
	mu.Unlock()
}

// Roll draws n distinct affix keys for position using a deterministic PRNG
// seeded by seed. Same seed + same position + same config always yields the
// same slots. n must be 1..4; 1 is allowed for single-slot rerolls.
//
// Sampling uses systematic PPS (Madow): one uniform offset in [0,total) is
// spread into n equally spaced points over the cumulative weight wheel. Every
// key has inclusion probability n*weight/total, so each family's hit rate
// matches its configured weight exactly, while a key can never occupy two
// slots. The method requires every key weight to fit one sampling interval
// (weight*n <= total), which the generated C2 pool satisfies.
func Roll(seed uint64, position string, n int) ([]Slot, error) {
	if n < 1 || n > SlotCount {
		return nil, fmt.Errorf("affix: slot count %d out of range 1..%d", n, SlotCount)
	}

	mu.RLock()
	pool := active
	mu.RUnlock()
	if pool == nil {
		return nil, ErrNotInitialized
	}

	poolForPosition, ok := pool.Pool(position)
	if !ok {
		return nil, fmt.Errorf("%w: unknown position %q", ErrPoolUnavailable, position)
	}
	keys := append([]catalog.AffixKeyWeight(nil), poolForPosition.Rollable()...)
	if len(keys) < n {
		return nil, fmt.Errorf("%w: position %q has %d rollable keys, need %d", ErrPoolUnavailable, position, len(keys), n)
	}
	// Fixed order keeps the seed reproducible even if config families are
	// reordered without changing weights.
	sort.Slice(keys, func(i, j int) bool { return keys[i].Key < keys[j].Key })

	total := int64(0)
	for _, key := range keys {
		total += key.Weight
	}
	if total <= 0 {
		return nil, fmt.Errorf("%w: position %q has zero total weight", ErrPoolUnavailable, position)
	}
	// Systematic sampling can only guarantee "one point per key" when no key
	// is wider than the sampling interval total/n.
	for _, key := range keys {
		if key.Weight*int64(n) > total {
			return nil, fmt.Errorf("affix: key %d weight %d exceeds %d-slot sampling interval", key.Key, key.Weight, n)
		}
	}

	rng := newSplitMix64(seed)
	offset := int64(rng.next() % uint64(total))
	slots := make([]Slot, 0, n)
	seen := make(map[uint16]struct{}, n)
	for k := 0; k < n; k++ {
		target := offset + int64(k)*total
		cum := int64(0)
		picked := -1
		for i, key := range keys {
			cum += key.Weight
			if target < cum*int64(n) {
				picked = i
				break
			}
		}
		if picked < 0 {
			return nil, fmt.Errorf("affix: systematic draw failed (target=%d total=%d)", target, total)
		}
		if _, dup := seen[keys[picked].Key]; dup {
			return nil, fmt.Errorf("affix: systematic draw repeated key %d", keys[picked].Key)
		}
		seen[keys[picked].Key] = struct{}{}
		slots = append(slots, Slot{Key: uint32(keys[picked].Key)})
	}
	return slots, nil
}

// Apply writes slots into the 181-byte equipment record. It validates every
// slot before writing, so an invalid input never leaves a partial update.
// Existing slots beyond len(slots) are cleared to zero; writes only cover
// +127..142, leaving +143..147 and +148+ untouched.
func Apply(record *[recordSize]byte, slots []Slot) error {
	if record == nil {
		return errors.New("affix: nil record")
	}
	if len(slots) > SlotCount {
		return fmt.Errorf("affix: %d slots exceed native capacity %d", len(slots), SlotCount)
	}
	for i, slot := range slots {
		if slot.Key == 0 || slot.Key > 0xFFFF {
			return fmt.Errorf("affix: slot %d id %d out of u16 range", i, slot.Key)
		}
		if slot.Value > 0xFFFF {
			return fmt.Errorf("affix: slot %d value %d out of u16 range", i, slot.Value)
		}
	}

	for i := 0; i < SlotCount; i++ {
		binary.LittleEndian.PutUint16(record[idOffset+i*2:], 0)
	}
	for i, slot := range slots {
		binary.LittleEndian.PutUint16(record[idOffset+i*2:], uint16(slot.Key))
	}
	// 断电态（DFO_AFFIX_VALUE_MODE=off，默认）：+135..142 在客户端 6 槽布局下是
	// id 槽 5/6（+135..138）、槽有效掩码（+139）与 qword 前段（+140..142），
	// 不是本服务的 value 区，整段原样保留，绝不清零、绝不覆盖。
	if CurrentValueMode() == ValueOff {
		return nil
	}
	for i := 0; i < SlotCount; i++ {
		binary.LittleEndian.PutUint16(record[valueOffset+i*2:], 0)
	}
	for i, slot := range slots {
		binary.LittleEndian.PutUint16(record[valueOffset+i*2:], uint16(slot.Value))
	}
	return nil
}

// WriteSlot replaces exactly one slot's id/value pair and leaves the other three
// slots byte for byte untouched. A zero Key clears that slot, which lets a
// single-slot reroll keep the remaining (possibly still empty) slots intact.
func WriteSlot(record *[recordSize]byte, slotIndex int, slot Slot) error {
	if record == nil {
		return errors.New("affix: nil record")
	}
	if slotIndex < 0 || slotIndex >= SlotCount {
		return fmt.Errorf("affix: slot index %d out of range 0..%d", slotIndex, SlotCount-1)
	}
	if slot.Key > 0xFFFF {
		return fmt.Errorf("affix: slot %d id %d out of u16 range", slotIndex, slot.Key)
	}
	if slot.Value > 0xFFFF {
		return fmt.Errorf("affix: slot %d value %d out of u16 range", slotIndex, slot.Value)
	}
	binary.LittleEndian.PutUint16(record[idOffset+slotIndex*2:], uint16(slot.Key))
	// 断电态：只写 id，不写 +135+2i。该字节在新布局下落在 id5/id6、+139 掩码
	// 或 qword 前段，写 0 会把掩码清零（玩家看到 0 行），等同白扣 8/16 T3。
	if CurrentValueMode() == ValueOff {
		return nil
	}
	binary.LittleEndian.PutUint16(record[valueOffset+slotIndex*2:], uint16(slot.Value))
	return nil
}

// splitMix64 is the deterministic PRNG for affix rolls. It does not use or
// seed the global math/rand source.
type splitMix64 struct {
	state uint64
}

func newSplitMix64(seed uint64) *splitMix64 {
	return &splitMix64{state: seed}
}

func (r *splitMix64) next() uint64 {
	r.state += 0x9E3779B97F4A7C15
	z := r.state
	z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9
	z = (z ^ (z >> 27)) * 0x94D049BB133111EB
	return z ^ (z >> 31)
}

// FailureKind classifies a Roll/Apply failure for the drop-side degrade log.
// Only the pool-availability failures are reported as "pool_not_ready"; anything
// else is a generation failure.
func FailureKind(err error) string {
	if err == nil {
		return ""
	}
	if errors.Is(err, ErrNotInitialized) || errors.Is(err, ErrPoolUnavailable) {
		return "pool_not_ready"
	}
	return "generate_failed"
}
