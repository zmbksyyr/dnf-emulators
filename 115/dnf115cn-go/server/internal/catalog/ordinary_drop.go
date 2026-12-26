package catalog

import (
	"dnflocal/internal/pvf"
	"fmt"
	"math"
)

// OrdinaryReward is one item/gold reward produced by the ordinary monster
// Roll. Item == 0 identifies the gold channel (Count is the gold amount);
// every other Item has Count == 1 in the ordinary path.
type OrdinaryReward struct {
	Item  uint32
	Count uint32
}

// OrdinaryOptions mirrors the ordinary Roll switches that are relevant to
// the A01 server-only path. Disabled models the old R01 dword gate; production
// callers leave it false. GoldBasis is 0 when no DungeonDrops profile is
// present (A01 boundary), in which case the monster level is used. DungeonID
// and DungeonLevel feed the G3 Independent filters; ExcludeWorld suppresses
// the World source (the old includeWorld argument defaults to true).
type OrdinaryOptions struct {
	IncludeItems bool
	IncludeGold  bool
	Disabled     bool
	GoldBasis    int
	MonsterID    uint32
	DungeonID    uint32
	DungeonLevel byte
	ExcludeWorld bool
}

// OrdinaryRandom is the small injectable random source used by the ordinary
// reward and clear-gold rules. NextInt(n) must return [0,n).
type OrdinaryRandom interface {
	NextInt(max int64) (int64, error)
}

type cryptoOrdinaryRandom struct{}

func (cryptoOrdinaryRandom) NextInt(max int64) (int64, error) {
	if max <= 0 {
		return 0, fmt.Errorf("invalid random range")
	}
	v, e := sourceRoll(uint64(max))
	if e != nil {
		return 0, e
	}
	return int64(v), nil
}

type ordinaryTables struct {
	rates           [][7]int64
	rarity          [][9]int64
	typeBonus       [5][4]float64
	difficultyBonus [5][5]float64
	gold            [][3]int64
	windows         [][3]int64
}

func ordinaryIntValue(t pvf.Token) (int64, error) {
	if t.Type != 0 {
		return 0, fmt.Errorf("expected integer PVF cell")
	}
	return int64(t.Value), nil
}

func ordinaryTable(cells []pvf.Token, tag string, width int, allowEmpty bool) ([][]int64, error) {
	raw := section(cells, tag)
	if len(raw) == 0 {
		if allowEmpty {
			return nil, nil
		}
		return nil, fmt.Errorf("missing PVF table %s", tag)
	}
	if len(raw)%width != 0 {
		return nil, fmt.Errorf("malformed PVF table %s", tag)
	}
	rows := make([][]int64, 0, len(raw)/width)
	for i := 0; i < len(raw); i += width {
		row := make([]int64, width)
		for j := 0; j < width; j++ {
			v, e := ordinaryIntValue(raw[i+j])
			if e != nil {
				return nil, fmt.Errorf("%s: %w", tag, e)
			}
			row[j] = v
		}
		rows = append(rows, row)
	}
	return rows, nil
}

// ordinaryFloatValue decodes the script's numeric cells. Native float cells
// are 32-bit floats; the conversion to float64 happens only after reading
// the exact stored Number, matching the old data layout.
func ordinaryFloatValue(t pvf.Token) (float64, error) {
	switch t.Type {
	case 0:
		return float64(t.Value), nil
	case 2:
		v := float64(t.Number)
		if math.IsNaN(v) || math.IsInf(v, 0) {
			return 0, fmt.Errorf("non-finite PVF number")
		}
		return v, nil
	default:
		return 0, fmt.Errorf("expected numeric PVF cell")
	}
}

func parseOrdinaryTables(g Gameplay) (ordinaryTables, error) {
	var t ordinaryTables
	mon, ok := g.Rules["etc/itemdropinfo_monseter.etc"]
	if !ok {
		return t, fmt.Errorf("ordinary monster drop rules not imported")
	}
	common, ok := g.Rules["etc/itemdropinfo_common.etc"]
	if !ok {
		return t, fmt.Errorf("ordinary common drop rules not imported")
	}

	rates, e := ordinaryTable(mon.Cells, "[drop prob]", 7, true)
	if e != nil {
		return t, e
	}
	for _, row := range rates {
		if row[0] > row[1] {
			return t, fmt.Errorf("invalid [drop prob] level range")
		}
	}
	t.rates = make([][7]int64, len(rates))
	for i, row := range rates {
		copy(t.rates[i][:], row)
	}

	rarity, e := ordinaryTable(mon.Cells, "[basis of rarity dicision]", 9, false)
	if e != nil {
		return t, e
	}
	if len(rarity) == 0 {
		return t, fmt.Errorf("empty rarity table")
	}
	t.rarity = make([][9]int64, len(rarity))
	for i, row := range rarity {
		copy(t.rarity[i][:], row)
	}

	readFloatTable := func(tag string, rows, width int) ([]float64, error) {
		raw := section(mon.Cells, tag)
		if len(raw) != rows*width {
			return nil, fmt.Errorf("malformed PVF table %s", tag)
		}
		out := make([]float64, len(raw))
		for i, cell := range raw {
			v, err := ordinaryFloatValue(cell)
			if err != nil {
				return nil, fmt.Errorf("%s: %w", tag, err)
			}
			if v < 0 {
				return nil, fmt.Errorf("%s contains negative rate", tag)
			}
			out[i] = v
		}
		return out, nil
	}
	typeRaw, e := readFloatTable("[monster type drop bonusrate]", 5, 4)
	if e != nil {
		return t, e
	}
	for ch := 0; ch < 5; ch++ {
		for rank := 0; rank < 4; rank++ {
			t.typeBonus[ch][rank] = typeRaw[ch*4+rank]
		}
	}
	diffRaw := section(mon.Cells, "[dungeon difficulty drop bonusrate]")
	if len(diffRaw) == 0 {
		// The old validator accepts a null difficulty table; Bonus(channel)
		// then returns 1.0 for every difficulty.
		for ch := 0; ch < 5; ch++ {
			for d := 0; d < 5; d++ {
				t.difficultyBonus[ch][d] = 1
			}
		}
	} else {
		diffBonus, e := readFloatTable("[dungeon difficulty drop bonusrate]", 5, 5)
		if e != nil {
			return t, e
		}
		for ch := 0; ch < 5; ch++ {
			for d := 0; d < 5; d++ {
				t.difficultyBonus[ch][d] = diffBonus[ch*5+d]
			}
		}
	}

	gold, e := ordinaryTable(common.Cells, "[gold drop ref table]", 3, false)
	if e != nil {
		return t, e
	}
	if len(gold) == 0 {
		return t, fmt.Errorf("empty gold drop table")
	}
	for _, row := range gold {
		if row[1] < 1 || row[2] < 1 {
			return t, fmt.Errorf("invalid gold drop range")
		}
	}
	t.gold = make([][3]int64, len(gold))
	for i, row := range gold {
		copy(t.gold[i][:], row)
	}

	windows, e := ordinaryTable(mon.Cells, "[item drop ref table]", 3, true)
	if e != nil {
		return t, e
	}
	t.windows = make([][3]int64, len(windows))
	for i, row := range windows {
		copy(t.windows[i][:], row)
	}
	return t, nil
}

func (t ordinaryTables) rateRow(level int64) *[7]int64 {
	for i := range t.rates {
		if t.rates[i][0] <= level && level <= t.rates[i][1] {
			return &t.rates[i]
		}
	}
	return nil
}

func (t ordinaryTables) goldRow(level int64) *[3]int64 {
	var found *[3]int64
	for i := range t.gold {
		if t.gold[i][0] <= level {
			found = &t.gold[i]
		}
	}
	return found
}

type ordinaryPoolRow struct {
	ID     uint32
	Weight int64
}

// ordinaryPool implements old 1.1.0 R08 directly from the pool factory
// sub_1413CB0A0 -> filter sub_1413CC1F0 / selector sub_1413CC270 and window
// predicate sub_141275E50: exact window row by level, rarity equality,
// low=max(1, level-window[1]), inclusive high=level+window[2], and
// missingCreationWeight for non-material rows with stored weight 0 (callers of
// sub_1413C92D0 pass 1, stored at X+0x48).
func (g Gameplay) ordinaryPool(level int, rarity int, material bool, windows [][3]int64) []ordinaryPoolRow {
	var window *[3]int64
	for i := range windows {
		if windows[i][0] == int64(level) {
			window = &windows[i]
			break
		}
	}
	if window == nil {
		return nil
	}
	low := int64(level) - window[1]
	if low < 1 {
		low = 1
	}
	high := int64(level) + window[2]
	if high < low {
		return nil
	}
	out := make([]ordinaryPoolRow, 0)
	for _, c := range g.DropCandidates {
		if c.Stackable != material || c.Rarity != int32(rarity) {
			continue
		}
		if int64(c.MinimumLevel) < low || int64(c.MinimumLevel) > high {
			continue
		}
		weight := int64(c.Weight)
		if !material && weight == 0 {
			// sub_1413CC270 replaces weight 0 on non-material rows with the
			// closure's missingCreationWeight at X+0x48; callers of
			// sub_1413C92D0 pass r8d=1 (stored as default 1).
			weight = 1
		}
		if weight <= 0 || c.ID == 0 {
			continue
		}
		out = append(out, ordinaryPoolRow{ID: c.ID, Weight: weight})
	}
	return out
}

// RollOrdinary implements the old 1.1.0 non-profile ordinary monster Roll
// path: gold channel 0 + item channels 1..3, followed by the G3 DropSources
// iterator (Monsters -> Independent -> World). Channel 4's probability cell is
// deliberately loaded/validated but not iterated, matching R06. It does not
// implement the profile/GM branches (R09/R10/R12/G2-d/G3-f/G4-c), which remain
// explicit boundaries.
func (g Gameplay) RollOrdinary(m Monster, difficulty byte, opts OrdinaryOptions, rnd OrdinaryRandom) ([]OrdinaryReward, error) {
	// R01 guard: level 0, rank > 3, difficulty > 4 or the old GM/context gate.
	if opts.Disabled || m.Level == 0 || m.Rank > 3 || difficulty > 4 {
		return nil, nil
	}
	if rnd == nil {
		rnd = cryptoOrdinaryRandom{}
	}
	tables, e := parseOrdinaryTables(g)
	if e != nil {
		return nil, e
	}
	level := int64(m.Level)
	rates := tables.rateRow(level)
	goldLevel := level
	if opts.GoldBasis > 0 {
		goldLevel = int64(opts.GoldBasis)
	}
	goldRates := tables.rateRow(goldLevel)
	goldRow := tables.goldRow(goldLevel)

	wins := func(channel int) (bool, error) {
		row := rates
		if channel == 0 {
			row = goldRates
		}
		if row == nil {
			return false, nil
		}
		prob := float64(row[channel+2]) * tables.typeBonus[channel][m.Rank] * tables.difficultyBonus[channel][difficulty]
		if prob < 0 {
			prob = 0
		}
		if prob > 10000 {
			prob = 10000
		}
		roll, err := rnd.NextInt(10000)
		if err != nil {
			return false, err
		}
		return float64(roll) < prob, nil
	}

	var out []OrdinaryReward
	// R05: gold is rolled before the item channels.
	if opts.IncludeGold && goldRow != nil {
		win, err := wins(0)
		if err != nil {
			return nil, err
		}
		if win {
			lo, hi := goldRow[1], goldRow[2]
			if lo > hi {
				lo, hi = hi, lo
			}
			roll, err := rnd.NextInt(hi - lo + 1)
			if err != nil {
				return nil, err
			}
			value := math.Floor(float64(lo+roll) * tables.difficultyBonus[0][difficulty])
			if value < 1 {
				value = 1 // G4 ordinary gold floor + maxsd 1.0
			}
			if math.IsNaN(value) || math.IsInf(value, 0) || value > math.MaxUint32 {
				return nil, fmt.Errorf("ordinary gold amount out of range")
			}
			if count := uint32(value); count != 0 {
				out = append(out, OrdinaryReward{Item: 0, Count: count})
			}
		}
	}
	if !opts.IncludeItems {
		return out, nil
	}
	// R06: normal path iterates channels 1..3 only, never channel 4.
	for channel := 1; channel <= 3; channel++ {
		win, err := wins(channel)
		if err != nil {
			return nil, err
		}
		if !win {
			continue
		}
		// R07: Next(1,1000001), then first row-0 rarity threshold >= roll.
		roll, err := rnd.NextInt(1000000)
		if err != nil {
			return nil, err
		}
		roll++
		rarity := -1
		for i, threshold := range tables.rarity[0] {
			if roll <= threshold {
				rarity = i
				break
			}
		}
		if rarity < 0 {
			continue
		}
		material := channel != 2
		pool := g.ordinaryPool(int(level), rarity, material, tables.windows)
		var sum int64
		for _, row := range pool {
			sum += row.Weight
		}
		if sum <= 0 {
			continue
		}
		pick, err := rnd.NextInt(sum)
		if err != nil {
			return nil, err
		}
		selected := false
		for _, row := range pool {
			pick -= row.Weight
			if pick < 0 {
				out = append(out, OrdinaryReward{Item: row.ID, Count: 1})
				selected = true
				break
			}
		}
		if !selected {
			return nil, fmt.Errorf("ordinary drop weight mismatch")
		}
	}
	// R11/G3: after the standard channels, append authored DropSources in the
	// exact order Monsters, Independent, World. DropSources == nil preserves
	// the pre-G3 baseline without consuming RNG.
	if g.DropSources != nil {
		monsterID := m.Template
		if opts.MonsterID != 0 {
			monsterID = opts.MonsterID
		}
		if e := g.rollOrdinaryDropSources(g.DropSources, monsterID, m.Level, difficulty, opts, rnd, &out); e != nil {
			return nil, e
		}
	}
	return out, nil
}

func ordinaryChoose(pool []OrdinaryWeightedDrop, rnd OrdinaryRandom) (uint32, error) {
	var sum int64
	for _, row := range pool {
		sum += row.Weight
	}
	if sum <= 0 {
		return 0, nil
	}
	pick, err := rnd.NextInt(sum)
	if err != nil {
		return 0, err
	}
	for _, row := range pool {
		pick -= row.Weight
		if pick < 0 {
			return row.Item, nil
		}
	}
	return 0, fmt.Errorf("Invalid weighted drop pool")
}

func ordinaryOccurrences(kind, probability int, rnd OrdinaryRandom) (int, error) {
	if probability <= 0 {
		return 0, nil
	}
	switch kind {
	case 0:
		roll, err := rnd.NextInt(1000000)
		if err != nil {
			return 0, err
		}
		if roll < int64(probability) {
			return 1, nil
		}
		return 0, nil
	case 1:
		roll, err := rnd.NextInt(1000000)
		if err != nil {
			return 0, err
		}
		n := probability / 1000000
		if roll < int64(probability%1000000) {
			n++
		}
		return n, nil
	default:
		return 0, fmt.Errorf("Unknown independent probability mode")
	}
}

func (g Gameplay) rollOrdinaryDropSources(src *OrdinaryDropSources, monsterID uint32, level, difficulty byte, opts OrdinaryOptions, rnd OrdinaryRandom, out *[]OrdinaryReward) error {
	// G3-a: Monsters[monster] -> Choose -> Reward(item, 1), including a
	// registered-zero row that consumes weight but yields nothing.
	if pool, ok := src.Monsters[monsterID]; ok {
		item, err := ordinaryChoose(pool, rnd)
		if err != nil {
			return err
		}
		if item != 0 {
			*out = append(*out, OrdinaryReward{Item: item, Count: 1})
		}
	}
	// G3-b: Independent[monster] entries with five filters and the nested
	// count/Occurrences loops.
	if entries, ok := src.Independent[monsterID]; ok {
		for _, entry := range entries {
			if int(difficulty) >= len(entry.Counts) ||
				(entry.MinimumLevel > 0 && int(opts.DungeonLevel) < entry.MinimumLevel) ||
				(entry.MaximumLevel > 0 && int(opts.DungeonLevel) > entry.MaximumLevel) ||
				(entry.Difficulty >= 0 && entry.Difficulty != int(difficulty)) {
				continue
			}
			excluded := false
			for _, d := range entry.ExcludedDungeons {
				if int64(d) == int64(opts.DungeonID) {
					excluded = true
					break
				}
			}
			if excluded {
				continue
			}
			for j := 0; j < entry.Counts[difficulty]; j++ {
				occurrences, err := ordinaryOccurrences(entry.Type, entry.Probabilities[difficulty], rnd)
				if err != nil {
					return err
				}
				for ; occurrences > 0; occurrences-- {
					var item uint32
					if len(entry.Pool) != 0 {
						item, err = ordinaryChoose(entry.Pool, rnd)
						if err != nil {
							return err
						}
					} else {
						item = entry.Item
					}
					if item != 0 {
						*out = append(*out, OrdinaryReward{Item: item, Count: 1})
					}
				}
			}
		}
	}
	// G3-c: World[level] gate consumes NextInt(100000) whenever the level row
	// exists, then walks the weighted pool on hit.
	if !opts.ExcludeWorld {
		if pool, ok := src.World[int(level)]; ok {
			var sum int64
			for _, row := range pool {
				sum += row.Weight
			}
			roll, err := rnd.NextInt(100000)
			if err != nil {
				return err
			}
			if roll < sum {
				item, err := ordinaryChoose(pool, rnd)
				if err != nil {
					return err
				}
				if item != 0 {
					*out = append(*out, OrdinaryReward{Item: item, Count: 1})
				}
			}
		}
	}
	return nil
}

// RollMonsterRewards is the tutorial/ordinary-dungeon integration entry point.
func (g Gameplay) RollMonsterRewards(m Monster, difficulty byte, includeGold bool) ([]OrdinaryReward, error) {
	return g.RollOrdinary(m, difficulty, OrdinaryOptions{IncludeItems: true, IncludeGold: includeGold}, nil)
}

// RollMonsterRewardsInDungeon is the dungeon-aware wrapper used by the
// tutorial death path. It supplies the G3 Independent DungeonID and
// BasisLevel; out-of-range Basis values are treated as 0 instead of wrapping
// a byte.
func (g Gameplay) RollMonsterRewardsInDungeon(m Monster, difficulty byte, includeGold bool, d Dungeon) ([]OrdinaryReward, error) {
	return g.RollMonsterRewardsInDungeonWithRandom(m, difficulty, includeGold, d, nil)
}

// RollMonsterRewardsInDungeonWithRandom is the deterministic test seam for
// the public DeathPackets entry point. Production callers pass nil and keep
// the crypto random source.
func (g Gameplay) RollMonsterRewardsInDungeonWithRandom(m Monster, difficulty byte, includeGold bool, d Dungeon, rnd OrdinaryRandom) ([]OrdinaryReward, error) {
	var basis byte
	if d.Basis >= 0 && d.Basis <= 255 {
		basis = byte(d.Basis)
	}
	return g.RollOrdinary(m, difficulty, OrdinaryOptions{
		IncludeItems: true, IncludeGold: includeGold,
		DungeonID: d.ID, DungeonLevel: basis,
	}, rnd)
}

// OrdinaryExperience returns the old Experience(level) curve value.
// Level 0 has no monster experience; levels 1..300 map to table index level-1.
func (g Gameplay) OrdinaryExperience(level byte) uint64 {
	if level == 0 {
		return 0
	}
	return g.MonsterExperience[uint16(level)]
}

func parseClearGoldMultipliers(rule Script) (float64, []float64, error) {
	const startTag = "[dungeon difficulty gold drop bonusrate]"
	const endTag = "[/dungeon difficulty gold drop bonusrate]"
	const blockTag = "[dungeon type]"
	inSection := false
	seen := 0
	var values []float64
	for i := 0; i < len(rule.Cells); i++ {
		c := rule.Cells[i]
		if c.Type == 3 {
			switch c.Text {
			case startTag:
				inSection = true
				continue
			case endTag:
				inSection = false
				continue
			case blockTag:
				if !inSection {
					continue
				}
				j := i + 1
				for j < len(rule.Cells) && rule.Cells[j].Type != 3 {
					j++
				}
				raw := rule.Cells[i+1 : j]
				vals := make([]float64, 0, len(raw))
				ok := true
				for _, token := range raw {
					v, e := ordinaryFloatValue(token)
					if e != nil {
						ok = false
						break
					}
					vals = append(vals, v)
				}
				if ok && len(vals) == 6 && vals[0] == -1 {
					seen++
					if seen > 1 {
						return 0, nil, fmt.Errorf("multiple -1 clear gold multiplier blocks")
					}
					values = vals
				}
				i = j - 1
				continue
			default:
				if !inSection {
					continue
				}
			}
		}
	}
	if seen != 1 {
		return 0, nil, fmt.Errorf("missing -1 clear gold multiplier block")
	}
	scalar := values[1]
	if math.IsNaN(scalar) || math.IsInf(scalar, 0) || scalar <= 0 {
		return 0, nil, fmt.Errorf("invalid PVF clear gold multiplier")
	}
	multipliers := append([]float64(nil), values[1:]...)
	return scalar, multipliers, nil
}

// RollClearGold implements G2/R17/R18 ClearGold for a specific difficulty.
// It returns 0 when no Gold row matches the basis. The ordinary path uses
// floor + checked uint32 and has no max(1) guarantee. Difficulty falls back
// to the scalar multiplier when it is outside the five-element array.
// The G2-e resource string was not opened byte-for-byte; the returned error
// only carries the inferred label "invalid PVF clear gold multiplier".
func (g Gameplay) RollClearGold(d Dungeon, difficulty byte, rnd OrdinaryRandom) (uint32, error) {
	if g.ClearDisabled(d) {
		return 0, nil
	}
	if d.Basis < 0 || d.Basis > 255 {
		return 0, fmt.Errorf("clear gold level outside source range")
	}
	if rnd == nil {
		rnd = cryptoOrdinaryRandom{}
	}
	rule, ok := g.Rules["etc/itemdropinfo_clearreward.etc"]
	if !ok {
		return 0, fmt.Errorf("clear gold rules not imported")
	}
	scalar, multipliers, e := parseClearGoldMultipliers(rule)
	if e != nil {
		return 0, e
	}
	mult := scalar
	if int(difficulty) < len(multipliers) {
		mult = multipliers[difficulty]
	}
	if math.IsNaN(mult) || math.IsInf(mult, 0) || mult <= 0 {
		return 0, fmt.Errorf("invalid PVF clear gold multiplier")
	}
	common, ok := g.Rules["etc/itemdropinfo_common.etc"]
	if !ok {
		return 0, fmt.Errorf("ordinary common drop rules not imported")
	}
	gold, e := ordinaryTable(common.Cells, "[gold drop ref table]", 3, false)
	if e != nil {
		return 0, e
	}
	for _, row := range gold {
		if row[1] < 1 || row[2] < 1 {
			return 0, fmt.Errorf("invalid gold drop range")
		}
	}
	basis := int64(d.Basis)
	var row []int64
	for _, candidate := range gold {
		if candidate[0] <= basis {
			row = candidate
		}
	}
	if row == nil {
		return 0, nil
	}
	lo, hi := row[1], row[2]
	if lo > hi {
		lo, hi = hi, lo
	}
	roll, e := rnd.NextInt(hi - lo + 1)
	if e != nil {
		return 0, e
	}
	value := math.Floor(float64(lo+roll) * mult)
	if math.IsNaN(value) || math.IsInf(value, 0) || value < 0 || value > math.MaxUint32 {
		return 0, fmt.Errorf("clear gold amount out of range")
	}
	return uint32(value), nil
}
