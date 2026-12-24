package affix

import (
	"context"
	"dfolan/internal/catalog"
	"encoding/binary"
	"errors"
	"fmt"
	"sort"
)

const (
	// RerollTier3 is the T3 crystal template charged by RerollAndApply
	// (configs/activity-economy.json crystal.tiers.t3).
	RerollTier3 = 3035
	// RerollCost is the whole-pool slot reroll fee in T3.
	RerollCost = 8
	// FamilyRerollCost is the family-directed slot reroll fee in T3.
	FamilyRerollCost = 16
	// ValueRerollCost is the value-only slot reroll fee in T3.
	ValueRerollCost = 16
	// ValuePityThreshold is the single-slot pity counter: the (threshold)th
	// consecutive value reroll that misses the top tier is forced to it.
	ValuePityThreshold = 120
)

// ErrNoRerollCandidate means every key the draw could use is already occupied
// by another slot (or is the slot's current key). Callers must treat it as a
// hard failure, not silently reuse a key.
var ErrNoRerollCandidate = errors.New("affix: no reroll candidate")

// SpendT3 charges the reroll fee through crystal.Service.Spend. Returning an
// error aborts before the 181-byte record is written.
type SpendT3 func(ctx context.Context, account int64, template uint32, amount uint32) error

// ReadSlots returns the four affix slots stored at +127..142. Bytes outside
// that region are not touched.
func ReadSlots(record *[recordSize]byte) []Slot {
	out := make([]Slot, SlotCount)
	if record == nil {
		return out
	}
	for i := 0; i < SlotCount; i++ {
		out[i] = Slot{
			Key:   uint32(binary.LittleEndian.Uint16(record[idOffset+i*2:])),
			Value: uint32(binary.LittleEndian.Uint16(record[valueOffset+i*2:])),
		}
	}
	return out
}

// Reroll keeps current[lockIndex] byte-for-byte (id and value) and redraws the
// other three slots with no repeated key. It is the "lock one entry and reroll
// the rest" form.
//
// Whole-item reroll (all four slots) is intentionally not offered: the real
// gameplay operations are the locked reroll and the single-slot directed
// reroll (RerollSlot), and no caller needs an all-four redraw.
//
// The draw is deterministic: same seed + same current + same config yields the
// same slots, and the global math/rand source is never used.
func Reroll(seed uint64, position string, current []Slot, lockIndex int, rarity uint8) ([]Slot, error) {
	if len(current) != SlotCount {
		return nil, fmt.Errorf("affix: reroll needs %d current slots, got %d", SlotCount, len(current))
	}
	if lockIndex < 0 || lockIndex >= SlotCount {
		return nil, fmt.Errorf("affix: lock index %d out of range 0..%d", lockIndex, SlotCount-1)
	}
	if current[lockIndex].Key == 0 {
		return nil, fmt.Errorf("affix: locked slot %d is empty", lockIndex)
	}

	mu.RLock()
	pool := active
	mu.RUnlock()
	if pool == nil {
		return nil, ErrNotInitialized
	}
	positionPool, ok := pool.Pool(position)
	if !ok {
		return nil, fmt.Errorf("affix: unknown position %q", position)
	}
	candidates := wholePoolCandidates(positionPool)
	if len(candidates) < SlotCount {
		return nil, fmt.Errorf("affix: position %q has %d rollable keys, need %d", position, len(candidates), SlotCount)
	}

	rng := newSplitMix64(seed)
	out := append([]Slot(nil), current...)
	used := map[uint32]struct{}{current[lockIndex].Key: {}}
	for i := 0; i < SlotCount; i++ {
		if i == lockIndex {
			continue
		}
		allowed := candidateSubset(candidates, used, current[i].Key)
		if len(allowed) == 0 {
			return nil, fmt.Errorf("%w: position %q slot %d", ErrNoRerollCandidate, position, i)
		}
		picked, err := drawWeighted(rng, allowed)
		if err != nil {
			return nil, err
		}
		slot := Slot{Key: uint32(picked.Key)}
		if err := AssignSlotValue(&slot, rarity, rng); err != nil {
			return nil, err
		}
		out[i] = slot
		used[uint32(picked.Key)] = struct{}{}
	}
	return out, nil
}

// RerollSlot redraws only current[slotIndex]; the other three slots are
// returned exactly as they came in. family == "" draws from the whole pool,
// otherwise only the named family is eligible. The new key never repeats a key
// held by the other three slots (or the slot's previous key, so a successful
// call always changes that slot). If no eligible key is left, it returns
// ErrNoRerollCandidate instead of reusing or downgrading.
//
// The rerolled slot's Value is written through AssignSlotValue so the active
// value mode is honoured (zero keeps 0, level/raw get a real value). The draw is
// deterministic and never touches the global random source.
func RerollSlot(seed uint64, position string, current []Slot, slotIndex int, family string, rarity uint8) ([]Slot, error) {
	if len(current) != SlotCount {
		return nil, fmt.Errorf("affix: slot reroll needs %d current slots, got %d", SlotCount, len(current))
	}
	if slotIndex < 0 || slotIndex >= SlotCount {
		return nil, fmt.Errorf("affix: slot index %d out of range 0..%d", slotIndex, SlotCount-1)
	}

	mu.RLock()
	pool := active
	mu.RUnlock()
	if pool == nil {
		return nil, ErrNotInitialized
	}
	positionPool, ok := pool.Pool(position)
	if !ok {
		return nil, fmt.Errorf("affix: unknown position %q", position)
	}

	var candidates []catalog.AffixKeyWeight
	if family == "" {
		candidates = wholePoolCandidates(positionPool)
	} else {
		candidates = familyCandidates(positionPool, family)
		if len(candidates) == 0 {
			return nil, fmt.Errorf("affix: position %q has no rollable family %q", position, family)
		}
	}

	used := make(map[uint32]struct{}, SlotCount)
	for i, slot := range current {
		if i == slotIndex {
			continue
		}
		used[slot.Key] = struct{}{}
	}
	allowed := candidateSubset(candidates, used, current[slotIndex].Key)
	if len(allowed) == 0 {
		return nil, fmt.Errorf("%w: position %q family %q slot %d", ErrNoRerollCandidate, position, family, slotIndex)
	}
	rng := newSplitMix64(seed)
	picked, err := drawWeighted(rng, allowed)
	if err != nil {
		return nil, err
	}
	slot := Slot{Key: uint32(picked.Key)}
	if err := AssignSlotValue(&slot, rarity, rng); err != nil {
		return nil, err
	}
	out := append([]Slot(nil), current...)
	out[slotIndex] = slot
	return out, nil
}

func wholePoolCandidates(positionPool *catalog.AffixPositionPool) []catalog.AffixKeyWeight {
	candidates := append([]catalog.AffixKeyWeight(nil), positionPool.Rollable()...)
	// Fixed order keeps the seed reproducible even if config families are
	// reordered without changing weights.
	sort.Slice(candidates, func(i, j int) bool { return candidates[i].Key < candidates[j].Key })
	return candidates
}

func familyCandidates(positionPool *catalog.AffixPositionPool, family string) []catalog.AffixKeyWeight {
	for _, candidateFamily := range positionPool.Families {
		if candidateFamily.Family != family {
			continue
		}
		out := make([]catalog.AffixKeyWeight, 0, len(candidateFamily.Keys))
		for _, key := range candidateFamily.Keys {
			if key.Weight > 0 {
				out = append(out, key)
			}
		}
		return out
	}
	return nil
}

// candidateSubset drops keys already used in this result and the slot's
// previous key, so a successful reroll always changes the slot and never
// repeats an id.
func candidateSubset(keys []catalog.AffixKeyWeight, used map[uint32]struct{}, previous uint32) []catalog.AffixKeyWeight {
	out := make([]catalog.AffixKeyWeight, 0, len(keys))
	for _, key := range keys {
		if _, taken := used[uint32(key.Key)]; taken {
			continue
		}
		if uint32(key.Key) == previous {
			continue
		}
		out = append(out, key)
	}
	return out
}

func drawWeighted(rng *splitMix64, keys []catalog.AffixKeyWeight) (catalog.AffixKeyWeight, error) {
	total := int64(0)
	for _, key := range keys {
		total += key.Weight
	}
	if total <= 0 {
		return catalog.AffixKeyWeight{}, errors.New("affix: candidate total weight is zero")
	}
	pick := int64(rng.next() % uint64(total))
	cum := int64(0)
	for _, key := range keys {
		cum += key.Weight
		if pick < cum {
			return key, nil
		}
	}
	return keys[len(keys)-1], nil
}

// RerollAndApply computes the single-slot reroll, dry-runs Apply on a copy,
// then charges the fee and only on success writes the caller's 181-byte record.
// A reroll or fee error leaves the record byte for byte unchanged.
//
// family == "" charges RerollCost (8) T3; a non-empty family charges
// FamilyRerollCost (16) T3. The fee always goes through the injected SpendT3,
// which production wires to crystal.Service.Spend.
func RerollAndApply(ctx context.Context, charge SpendT3, account int64, seed uint64, position, family string, record *[recordSize]byte, slotIndex int, rarity uint8) ([]Slot, error) {
	if record == nil {
		return nil, errors.New("affix: nil record")
	}
	if charge == nil {
		return nil, errors.New("affix: nil reroll fee")
	}
	current := ReadSlots(record)
	cost := uint32(RerollCost)
	if family != "" {
		cost = FamilyRerollCost
	}
	slots, err := RerollSlot(seed, position, current, slotIndex, family, rarity)
	if err != nil {
		return nil, err
	}
	next := *record
	if err = Apply(&next, slots); err != nil {
		return nil, err
	}
	if err = charge(ctx, account, RerollTier3, cost); err != nil {
		return nil, err
	}
	*record = next
	return slots, nil
}

// RerollValue is the value-only reroll: the slot's key is carried over
// untouched, only its value is redrawn from the rarity's tier table. This keeps
// a player's family-directed key from being washed away by a value reroll.
//
// pity is the persisted single-slot counter of consecutive non-top rolls. When
// pity+1 >= ValuePityThreshold the top tier is forced; the returned top flag is
// true exactly when the drawn tier is the last one, and the caller resets the
// counter on true, increments it on false.
func RerollValue(seed uint64, current []Slot, slotIndex int, rarity uint8, pity int) ([]Slot, bool, error) {
	if len(current) != SlotCount {
		return nil, false, fmt.Errorf("affix: value reroll needs %d current slots, got %d", SlotCount, len(current))
	}
	if slotIndex < 0 || slotIndex >= SlotCount {
		return nil, false, fmt.Errorf("affix: slot index %d out of range 0..%d", slotIndex, SlotCount-1)
	}
	if current[slotIndex].Key == 0 {
		return nil, false, fmt.Errorf("affix: slot %d has no affix key", slotIndex)
	}
	r, err := valueLevelRange(rarity)
	if err != nil {
		return nil, false, err
	}
	if len(r.Tiers) == 0 {
		return nil, false, fmt.Errorf("affix: value reroll needs a tiered table, rarity %d has none", rarity)
	}
	if pity < 0 {
		pity = 0
	}
	value, top, err := drawTierValue(r, newSplitMix64(seed), pity+1 >= ValuePityThreshold)
	if err != nil {
		return nil, false, err
	}
	out := append([]Slot(nil), current...)
	out[slotIndex].Value = value
	return out, top, nil
}

// valueLevelRange looks up one rarity's range, requiring the level table to be
// loaded and the active mode to be level. It never falls back to zero.
func valueLevelRange(rarity uint8) (ValueLevelRange, error) {
	valueState.mu.RLock()
	mode, table := valueState.mode, valueState.table
	valueState.mu.RUnlock()
	if mode != ValueLevel {
		return ValueLevelRange{}, fmt.Errorf("affix: value reroll requires DFO_AFFIX_VALUE_MODE=level")
	}
	if table == nil {
		return ValueLevelRange{}, fmt.Errorf("affix: value mode level is not initialized")
	}
	r, ok := table.Rarities[fmt.Sprintf("%d", rarity)]
	if !ok {
		return ValueLevelRange{}, fmt.Errorf("affix: value level table has no range for rarity %d", rarity)
	}
	return r, nil
}

// RerollValueAndApply computes the value-only reroll, dry-runs Apply on a copy,
// then charges ValueRerollCost (16) T3 and only on success writes the record.
// A draw or fee error leaves the record byte for byte unchanged.
func RerollValueAndApply(ctx context.Context, charge SpendT3, account int64, seed uint64, record *[recordSize]byte, slotIndex int, rarity uint8, pity int) ([]Slot, bool, error) {
	if record == nil {
		return nil, false, errors.New("affix: nil record")
	}
	if charge == nil {
		return nil, false, errors.New("affix: nil reroll fee")
	}
	// 数值重铸断电：181B 不承载词缀数值，禁止走到扣费。
	if CurrentValueMode() == ValueOff {
		return nil, false, ErrValueRerollUnavailable
	}
	current := ReadSlots(record)
	slots, top, err := RerollValue(seed, current, slotIndex, rarity, pity)
	if err != nil {
		return nil, false, err
	}
	next := *record
	if err = Apply(&next, slots); err != nil {
		return nil, false, err
	}
	if err = charge(ctx, account, RerollTier3, ValueRerollCost); err != nil {
		return nil, false, err
	}
	*record = next
	return slots, top, nil
}
