package catalog

import (
	"fmt"
	"math"
	"strings"

	"dnflocal/internal/pvf"
)

// PaidUpgradeOutcome is the penalty row selected from etc/upgrade.etc or
// etc/amplifyupgrade.etc for one paid upgrade attempt (CN 1.0.3
// PvfPaidUpgrade.cs).
type PaidUpgradeOutcome struct {
	Weapon        bool
	FailureWeight int
	Penalty       byte
	Decrease      byte
}

// PaidUpgradeQuote is the material/gold requirement and failure outcome for a
// paid upgrade request.
type PaidUpgradeQuote struct {
	Material            uint32
	Count               uint32
	Gold                uint32
	Outcome             PaidUpgradeOutcome
	FailureIncrement    uint32
	AlternativeMaterial uint32
}

type paidTableRow struct {
	weapon   PaidUpgradeOutcome
	other    PaidUpgradeOutcome
	material uint32
	count    uint32
}

type paidLevelWeight struct {
	level   int
	weights [4]float32
}

type paidSafeKey struct {
	level  int
	weapon bool
}

type paidSafeRow struct {
	level            int
	weapon           bool
	failureWeight    int
	decrease         int
	failureIncrement byte
	material         uint32
	count            uint32
	gold             uint32
}

// PaidUpgradeTable is the parsed subset of one 255-row paid upgrade table.
type PaidUpgradeTable struct {
	Mode                   UpgradeMode
	TypeWeights            []float32
	Costs                  []float32
	Costs100               []float32
	RarityWeights          [9]float32
	Rarity100Weights       [9]float32
	LevelWeights           []paidLevelWeight
	SafeMinLevel           int
	SafeRarities           map[int]bool
	SafeReplaceItem        uint32
	DisjointBonusItem      uint32
	DestructionMinLevel    int
	DestructionLevelOffset int
	DestructionRarity      map[int]float32
	SafeMaterials          map[uint32]bool
	SafeRows               map[paidSafeKey]paidSafeRow
	rows                   []paidTableRow
}

var paidRarityNames = map[string]int{
	"common": 0, "uncommon": 1, "rare": 2, "unique": 3, "epic": 4,
	"chronicle": 5, "legendary": 6, "mythology": 7, "primeval": 8,
}

func readPaidUpgradeTable(a *pvf.Archive, path, want string, mode UpgradeMode) (*PaidUpgradeTable, error) {
	cells, err := a.Tokens(path)
	if err != nil {
		return nil, fmt.Errorf("paid upgrade: read %s: %w", path, err)
	}
	start := -1
	for i, t := range cells {
		if t.Type == 3 && strings.EqualFold(t.Text, "[table type]") && i+1 < len(cells) && cells[i+1].Type == 6 && cells[i+1].Text == want {
			start = i
			break
		}
	}
	if start < 0 {
		return nil, fmt.Errorf("paid upgrade: %s has no [table type] %s", path, want)
	}
	end := -1
	for i := start + 2; i < len(cells); i++ {
		if cells[i].Type == 3 && strings.EqualFold(cells[i].Text, "[/table]") {
			end = i
			break
		}
	}
	if end < 0 || end <= start+2 || (end-start-2)%24 != 0 {
		return nil, fmt.Errorf("paid upgrade: unsupported %s table shape", want)
	}
	body := cells[start+2 : end]
	out := &PaidUpgradeTable{Mode: mode, SafeRarities: map[int]bool{}, SafeMaterials: map[uint32]bool{}, SafeRows: map[paidSafeKey]paidSafeRow{}, DestructionRarity: map[int]float32{}}
	out.rows = make([]paidTableRow, 0, len(body)/24)
	for r := 0; r < len(body)/24; r++ {
		rowTokens := body[r*24 : (r+1)*24]
		row, err := parsePaidRow(mode, r, rowTokens)
		if err != nil {
			return nil, fmt.Errorf("paid upgrade: %s row %d: %w", want, r, err)
		}
		out.rows = append(out.rows, row)
	}
	if len(out.rows) < 31 {
		return nil, fmt.Errorf("paid upgrade: %s has only %d rows", want, len(out.rows))
	}

	if vals, ok, err := paidSectionNumbers(cells, "[type]"); err != nil {
		return nil, fmt.Errorf("paid upgrade: %s [type]: %w", want, err)
	} else if !ok || len(vals) < 2 {
		return nil, fmt.Errorf("paid upgrade: %s missing [type]", want)
	} else {
		for _, v := range vals {
			f := float32(v)
			if math.IsNaN(float64(f)) || math.IsInf(float64(f), 0) || f < 0 {
				return nil, fmt.Errorf("paid upgrade: %s invalid [type] weight %v", want, v)
			}
			out.TypeWeights = append(out.TypeWeights, f)
		}
	}
	if vals, ok, err := paidSectionNumbers(cells, "[cost]"); err != nil {
		return nil, fmt.Errorf("paid upgrade: %s [cost]: %w", want, err)
	} else if !ok || len(vals) < 96 {
		return nil, fmt.Errorf("paid upgrade: %s missing/short [cost]", want)
	} else {
		for _, v := range vals {
			f := float32(v)
			if math.IsNaN(float64(f)) || math.IsInf(float64(f), 0) || f < 0 {
				return nil, fmt.Errorf("paid upgrade: %s invalid [cost] %v", want, v)
			}
			out.Costs = append(out.Costs, f)
		}
	}
	if vals, ok, err := paidSectionNumbers(cells, "[cost 100lv]"); err != nil {
		return nil, fmt.Errorf("paid upgrade: %s [cost 100lv]: %w", want, err)
	} else if !ok || len(vals) != 20 {
		return nil, fmt.Errorf("paid upgrade: %s [cost 100lv] count=%d want 20", want, len(vals))
	} else {
		for _, v := range vals {
			f := float32(v)
			if math.IsNaN(float64(f)) || math.IsInf(float64(f), 0) || f <= 0 {
				return nil, fmt.Errorf("paid upgrade: %s invalid [cost 100lv] %v", want, v)
			}
			out.Costs100 = append(out.Costs100, f)
		}
	}
	if vals, ok, err := paidSectionNumbers(cells, "[cost weights by rarity]"); err != nil {
		return nil, fmt.Errorf("paid upgrade: %s rarity weights: %w", want, err)
	} else if !ok || len(vals) != 9 {
		return nil, fmt.Errorf("paid upgrade: %s rarity weights count=%d want 9", want, len(vals))
	} else {
		for i, v := range vals {
			f := float32(v)
			if math.IsNaN(float64(f)) || math.IsInf(float64(f), 0) || f <= 0 {
				return nil, fmt.Errorf("paid upgrade: %s invalid rarity weight %v", want, v)
			}
			out.RarityWeights[i] = f
		}
	}
	if vals, ok, err := paidSectionNumbers(cells, "[cost weights by rarity 100lv]"); err != nil {
		return nil, fmt.Errorf("paid upgrade: %s rarity100 weights: %w", want, err)
	} else if !ok || len(vals) != 9 {
		return nil, fmt.Errorf("paid upgrade: %s rarity100 weights count=%d want 9", want, len(vals))
	} else {
		for i, v := range vals {
			f := float32(v)
			if math.IsNaN(float64(f)) || math.IsInf(float64(f), 0) || f <= 0 {
				return nil, fmt.Errorf("paid upgrade: %s invalid rarity100 weight %v", want, v)
			}
			out.Rarity100Weights[i] = f
		}
	}
	if vals, ok, err := paidSectionNumbers(cells, "[cost weight by upgrade level]"); err != nil {
		return nil, fmt.Errorf("paid upgrade: %s level weights: %w", want, err)
	} else if ok && len(vals) > 0 {
		if len(vals)%5 != 0 {
			return nil, fmt.Errorf("paid upgrade: %s level weight count %d not multiple of 5", want, len(vals))
		}
		seen := map[int]bool{}
		for i := 0; i < len(vals); i += 5 {
			level := int(math.Round(vals[i]))
			if level < 0 || level > 30 || seen[level] {
				return nil, fmt.Errorf("paid upgrade: %s invalid level weight level %d", want, level)
			}
			seen[level] = true
			lw := paidLevelWeight{level: level}
			for j := 0; j < 4; j++ {
				f := float32(vals[i+1+j])
				if math.IsNaN(float64(f)) || math.IsInf(float64(f), 0) || f <= 0 {
					return nil, fmt.Errorf("paid upgrade: %s invalid level weight %v", want, vals[i+1+j])
				}
				lw.weights[j] = f
			}
			out.LevelWeights = append(out.LevelWeights, lw)
		}
	}

	minLevel, ok, err := paidSafeCondition(cells)
	if err != nil {
		return nil, fmt.Errorf("paid upgrade: %s safe condition: %w", want, err)
	}
	if !ok {
		return nil, fmt.Errorf("paid upgrade: %s missing [safe upgrade item condition]", want)
	}
	out.SafeMinLevel = minLevel
	rarities, ok, err := paidSafeRarities(cells)
	if err != nil {
		return nil, fmt.Errorf("paid upgrade: %s usable rarity: %w", want, err)
	}
	if !ok || len(rarities) == 0 {
		return nil, fmt.Errorf("paid upgrade: %s missing [usable rarity]", want)
	}
	for _, name := range rarities {
		idx, ok := paidRarityNames[strings.ToLower(strings.TrimSpace(name))]
		if !ok {
			return nil, fmt.Errorf("paid upgrade: %s unknown usable rarity %q", want, name)
		}
		out.SafeRarities[idx] = true
	}
	replace, ok, err := paidSectionSingleInt(cells, "[safe upgrade replace item]")
	if err != nil || !ok || replace <= 0 {
		return nil, fmt.Errorf("paid upgrade: %s invalid [safe upgrade replace item] (%d, %v)", want, replace, err)
	}
	out.SafeReplaceItem = uint32(replace)
	bonusItem, ok, err := paidSectionSingleInt(cells, "[disjoint bonus item]")
	if err != nil || !ok || bonusItem <= 0 || bonusItem > int64(^uint32(0)) {
		return nil, fmt.Errorf("paid upgrade: %s invalid [disjoint bonus item] (%d, %v)", want, bonusItem, err)
	}
	out.DisjointBonusItem = uint32(bonusItem)
	minBonusLevel, ok, err := paidSectionSingleInt(cells, "[equip level const]")
	if err != nil || !ok || minBonusLevel < 0 || minBonusLevel > 115 {
		return nil, fmt.Errorf("paid upgrade: %s invalid [equip level const] (%d, %v)", want, minBonusLevel, err)
	}
	out.DestructionMinLevel = int(minBonusLevel)
	levelOffset, ok, err := paidSectionSingleInt(cells, "[upgrade const for bonus item count]")
	if err != nil || !ok || levelOffset < 0 || levelOffset > 254 {
		return nil, fmt.Errorf("paid upgrade: %s invalid [upgrade const for bonus item count] (%d, %v)", want, levelOffset, err)
	}
	out.DestructionLevelOffset = int(levelOffset)
	if weightTokens, ok := paidSectionValues(cells, "[upgrade failed bonus weight by rarity]"); ok {
		if len(weightTokens)%2 != 0 {
			return nil, fmt.Errorf("paid upgrade: %s invalid [upgrade failed bonus weight by rarity] count=%d", want, len(weightTokens))
		}
		for i := 0; i < len(weightTokens); i += 2 {
			nameToken, weightToken := weightTokens[i], weightTokens[i+1]
			if nameToken.Type != 6 {
				return nil, fmt.Errorf("paid upgrade: %s destruction rarity token %d is not text", want, i)
			}
			idx, found := paidRarityNames[strings.ToLower(strings.TrimSpace(nameToken.Text))]
			if !found {
				return nil, fmt.Errorf("paid upgrade: %s unknown destruction rarity %q", want, nameToken.Text)
			}
			if _, dup := out.DestructionRarity[idx]; dup {
				return nil, fmt.Errorf("paid upgrade: %s duplicate destruction rarity %d", want, idx)
			}
			var weight float64
			switch weightToken.Type {
			case 0:
				weight = float64(weightToken.Value)
			case 2:
				weight = float64(weightToken.Number)
			default:
				return nil, fmt.Errorf("paid upgrade: %s destruction rarity %d weight is not numeric", want, idx)
			}
			f := float32(weight)
			if math.IsNaN(float64(f)) || math.IsInf(float64(f), 0) || f < 0 {
				return nil, fmt.Errorf("paid upgrade: %s invalid destruction rarity weight %v", want, weight)
			}
			out.DestructionRarity[idx] = f
		}
	}
	if vals, ok, err := paidSectionNumbers(cells, "[safe upgrade]"); err != nil {
		return nil, fmt.Errorf("paid upgrade: %s safe rows: %w", want, err)
	} else if !ok || len(vals) == 0 || len(vals)%8 != 0 {
		return nil, fmt.Errorf("paid upgrade: %s invalid [safe upgrade] shape count=%d", want, len(vals))
	} else {
		for i := 0; i < len(vals); i += 8 {
			r := paidSafeRow{
				level:            int(math.Round(vals[i])),
				weapon:           vals[i+1] != 0,
				failureWeight:    int(math.Round(vals[i+2])),
				decrease:         int(math.Round(vals[i+3])),
				failureIncrement: byte(math.Round(vals[i+4])),
				material:         uint32(math.Round(vals[i+5])),
				count:            uint32(math.Round(vals[i+6])),
				gold:             uint32(math.Round(vals[i+7])),
			}
			if r.level < 0 || r.level > 254 || r.failureWeight < 0 || r.failureWeight > 100000 || r.decrease < 0 || r.decrease > 100000 || r.failureIncrement == 0 || r.material == 0 || r.count == 0 || r.gold == 0 {
				return nil, fmt.Errorf("paid upgrade: %s invalid safe row %d: %+v", want, i/8, r)
			}
			key := paidSafeKey{level: r.level, weapon: r.weapon}
			if _, dup := out.SafeRows[key]; dup {
				return nil, fmt.Errorf("paid upgrade: %s duplicate safe row %+v", want, key)
			}
			out.SafeRows[key] = r
			out.SafeMaterials[r.material] = true
		}
		out.SafeMaterials[out.SafeReplaceItem] = true
	}
	return out, nil
}

func parsePaidRow(mode UpgradeMode, index int, rowTokens []pvf.Token) (paidTableRow, error) {
	nums := make([]float64, 24)
	for i, t := range rowTokens {
		if t.Type != 0 && t.Type != 2 {
			return paidTableRow{}, fmt.Errorf("cell %d is not numeric", i)
		}
		if i < 8 || i > 13 {
			if t.Type == 0 {
				nums[i] = float64(t.Value)
			} else {
				nums[i] = float64(t.Number)
			}
		} else {
			n, err := amplTokenInt(t)
			if err != nil {
				return paidTableRow{}, fmt.Errorf("cell %d: %w", i, err)
			}
			nums[i] = float64(n)
		}
	}
	material, err := amplTokenInt(rowTokens[14])
	if err != nil || material <= 0 {
		return paidTableRow{}, fmt.Errorf("invalid material cell 14")
	}
	count, err := amplTokenInt(rowTokens[15])
	if err != nil || count <= 0 || count > int64(^uint32(0)) {
		return paidTableRow{}, fmt.Errorf("invalid material count cell 15: %v (count=%d)", err, count)
	}
	if mode == UpgradeModeReinforce {
		w, err := strictPaidOutcome(nums[8], nums[10], nums[11], true, 9, 9, 9)
		if err != nil {
			return paidTableRow{}, fmt.Errorf("weapon outcome: %w", err)
		}
		o, err := strictPaidOutcome(nums[9], nums[12], nums[13], false, 9, 9, 9)
		if err != nil {
			return paidTableRow{}, fmt.Errorf("other outcome: %w", err)
		}
		return paidTableRow{weapon: w, other: o, material: uint32(material), count: uint32(count)}, nil
	}
	w, err := strictPaidOutcome(nums[8], nums[10], nums[11], true, 9, 9, 9)
	if err != nil {
		return paidTableRow{}, fmt.Errorf("weapon outcome: %w", err)
	}
	o, err := strictPaidOutcome(nums[8], nums[10], nums[11], false, 9, 9, 9)
	if err != nil {
		return paidTableRow{}, fmt.Errorf("other outcome: %w", err)
	}
	_ = index
	return paidTableRow{weapon: w, other: o, material: uint32(material), count: uint32(count)}, nil
}

func strictPaidOutcome(fw, penalty, decrease float64, weapon bool, minFW, minPenalty, maxPenalty float64) (PaidUpgradeOutcome, error) {
	if math.Trunc(fw) != fw || fw < 0 || fw > 100000 {
		return PaidUpgradeOutcome{}, fmt.Errorf("failure weight %v out of range", fw)
	}
	if math.Trunc(penalty) != penalty || penalty < 1 || penalty > 3 {
		return PaidUpgradeOutcome{}, fmt.Errorf("penalty %v out of range", penalty)
	}
	if math.Trunc(decrease) != decrease || decrease < 0 || decrease > 255 {
		return PaidUpgradeOutcome{}, fmt.Errorf("decrease %v out of range", decrease)
	}
	return PaidUpgradeOutcome{Weapon: weapon, FailureWeight: int(fw), Penalty: byte(penalty), Decrease: byte(decrease)}, nil
}

func paidSectionValues(cells []pvf.Token, tag string) ([]pvf.Token, bool) {
	for i, t := range cells {
		if t.Type != 3 || !strings.EqualFold(t.Text, tag) {
			continue
		}
		j := i + 1
		for j < len(cells) && cells[j].Type != 3 {
			j++
		}
		return cells[i+1 : j], true
	}
	return nil, false
}

func paidSectionNumbers(cells []pvf.Token, tag string) ([]float64, bool, error) {
	vals, ok := paidSectionValues(cells, tag)
	if !ok {
		return nil, false, nil
	}
	out := make([]float64, 0, len(vals))
	for i, t := range vals {
		switch t.Type {
		case 0:
			out = append(out, float64(t.Value))
		case 2:
			out = append(out, float64(t.Number))
		default:
			return nil, true, fmt.Errorf("value %d is not numeric (type=%d text=%q)", i, t.Type, t.Text)
		}
	}
	return out, true, nil
}

func paidSectionSingleInt(cells []pvf.Token, tag string) (int64, bool, error) {
	vals, ok := paidSectionValues(cells, tag)
	if !ok {
		return 0, false, nil
	}
	if len(vals) != 1 {
		return 0, true, fmt.Errorf("count=%d want 1", len(vals))
	}
	n, err := amplTokenInt(vals[0])
	if err != nil {
		return 0, true, err
	}
	return n, true, nil
}

func paidSafeCondition(cells []pvf.Token) (int, bool, error) {
	for i, t := range cells {
		if t.Type != 3 || !strings.EqualFold(t.Text, "[safe upgrade item condition]") {
			continue
		}
		level := -1
		for j := i + 1; j < len(cells); j++ {
			if cells[j].Type != 3 {
				continue
			}
			if strings.EqualFold(cells[j].Text, "[/safe upgrade item condition]") {
				break
			}
			if strings.EqualFold(cells[j].Text, "[level]") && j+1 < len(cells) {
				n, err := amplTokenInt(cells[j+1])
				if err != nil {
					return 0, true, err
				}
				level = int(n)
			}
		}
		if level < 0 {
			return 0, true, fmt.Errorf("missing [level]")
		}
		return level, true, nil
	}
	return 0, false, nil
}

func paidSafeRarities(cells []pvf.Token) ([]string, bool, error) {
	for i, t := range cells {
		if t.Type != 3 || !strings.EqualFold(t.Text, "[usable rarity]") {
			continue
		}
		out := []string{}
		for j := i + 1; j < len(cells) && cells[j].Type != 3; j++ {
			if cells[j].Type != 6 {
				return nil, true, fmt.Errorf("non-text usable rarity token type=%d", cells[j].Type)
			}
			out = append(out, cells[j].Text)
		}
		return out, true, nil
	}
	return nil, false, nil
}

func (c *UpgradeTicketCatalog) paidTable(mode UpgradeMode) *PaidUpgradeTable {
	if c == nil {
		return nil
	}
	if mode == UpgradeModeReinforce {
		return c.paidNormalTable
	}
	if mode == UpgradeModeAmplify {
		return c.paidAmplifyTable
	}
	return nil
}

// IsPaidMaterial mirrors Cn115UpgradeTickets.IsMaterial: normal mode uses the
// table's paid material (3037), amplify uses 3242, and safe adds the safe /
// replacement materials.
func (c *UpgradeTicketCatalog) IsPaidMaterial(mode UpgradeMode, item uint32, safe bool) bool {
	t := c.paidTable(mode)
	if t == nil || item == 0 {
		return false
	}
	if safe {
		return t.SafeMaterials[item]
	}
	return len(t.rows) > 0 && item == t.rows[0].material
}

// RequirePaid validates target constraints and returns the paid-upgrade quote
// for a single attempt (Cn115UpgradeTickets.UsePaid).
func (c *UpgradeTicketCatalog) RequirePaid(mode UpgradeMode, level byte, target EquipmentRule, protectedDestruction, safe bool, failures byte) (PaidUpgradeQuote, error) {
	t := c.paidTable(mode)
	if t == nil {
		return PaidUpgradeQuote{}, fmt.Errorf("paid upgrade: mode %d unavailable", mode)
	}
	if level >= 31 {
		return PaidUpgradeQuote{}, fmt.Errorf("paid upgrade: level %d out of range", level)
	}
	if target.Rarity < 0 || target.Rarity > 8 {
		return PaidUpgradeQuote{}, fmt.Errorf("paid upgrade: rarity %d out of range", target.Rarity)
	}
	if target.MinimumLevel < 0 || target.MinimumLevel > 115 {
		return PaidUpgradeQuote{}, fmt.Errorf("paid upgrade: minimum level %d out of range", target.MinimumLevel)
	}
	if paidEquipmentTypeIndex(target.Type) < 0 {
		return PaidUpgradeQuote{}, fmt.Errorf("paid upgrade: unsupported target equipment type %q", target.Type)
	}
	if mode == UpgradeModeAmplify && target.Rarity < 2 {
		return PaidUpgradeQuote{}, fmt.Errorf("paid upgrade: amplification requires rarity >= 2")
	}
	if safe {
		if target.MinimumLevel < t.SafeMinLevel {
			return PaidUpgradeQuote{}, fmt.Errorf("paid upgrade: safe upgrade requires target minimum level >= %d, got %d", t.SafeMinLevel, target.MinimumLevel)
		}
		if !t.SafeRarities[target.Rarity] {
			return PaidUpgradeQuote{}, fmt.Errorf("paid upgrade: safe upgrade rarity %d not allowed", target.Rarity)
		}
	}
	equip, err := c.EquipmentScript(target.Template)
	if err != nil {
		return PaidUpgradeQuote{}, fmt.Errorf("paid upgrade: target equipment %d: %w", target.Template, err)
	}
	if err := validatePaidTargetEquipment(equip, mode); err != nil {
		return PaidUpgradeQuote{}, err
	}
	isWeapon := target.Type == "[weapon]"
	if safe {
		row, ok := t.SafeRows[paidSafeKey{level: int(level), weapon: isWeapon}]
		if !ok {
			return PaidUpgradeQuote{}, fmt.Errorf("paid upgrade: target outside safe table (level=%d weapon=%v)", level, isWeapon)
		}
		fw := row.failureWeight - row.decrease*int(failures)
		if fw < 0 {
			fw = 0
		}
		return PaidUpgradeQuote{
			Material:            row.material,
			Count:               row.count,
			Gold:                row.gold,
			AlternativeMaterial: t.SafeReplaceItem,
			FailureIncrement:    uint32(row.failureIncrement),
			Outcome:             PaidUpgradeOutcome{Weapon: isWeapon, FailureWeight: fw, Penalty: 1, Decrease: 0},
		}, nil
	}
	if int(level) >= len(t.rows) {
		return PaidUpgradeQuote{}, fmt.Errorf("paid upgrade: level %d outside table", level)
	}
	row := t.rows[level]
	outcome := row.other
	if isWeapon {
		outcome = row.weapon
	}
	if outcome.Penalty == 3 && !protectedDestruction {
		return PaidUpgradeQuote{}, fmt.Errorf("paid upgrade: destruction (penalty 3) without protection is not implemented")
	}
	gold, err := paidGoldQuote(t, level, target)
	if err != nil {
		return PaidUpgradeQuote{}, err
	}
	return PaidUpgradeQuote{Material: row.material, Count: row.count, Gold: gold, Outcome: outcome}, nil
}

// DestructionBonus mirrors PvfPaidUpgrade.DestructionBonus: the failed
// upgrade compensation item is the table's [disjoint bonus item], and the
// count is trunc((level-offset)^2 * rarityWeight) when the target meets the
// minimum-level gate and level is above the offset.
func (c *UpgradeTicketCatalog) DestructionBonus(mode UpgradeMode, level byte, target EquipmentRule) (uint32, uint32, error) {
	if c == nil || mode > UpgradeModeAmplify {
		return 0, 0, fmt.Errorf("paid upgrade: invalid destruction mode %d", mode)
	}
	t := c.paidTable(mode)
	if t == nil {
		return 0, 0, fmt.Errorf("paid upgrade: invalid destruction mode %d", mode)
	}
	if target.Rarity < 0 || target.Rarity > 8 {
		return 0, 0, fmt.Errorf("paid upgrade: destruction rarity %d out of range", target.Rarity)
	}
	if t.DisjointBonusItem == 0 {
		return 0, 0, fmt.Errorf("paid upgrade: missing destruction bonus item")
	}
	n := int(level) - t.DestructionLevelOffset
	var value float32
	if target.MinimumLevel >= t.DestructionMinLevel && n > 0 {
		value = float32(n*n) * t.DestructionRarity[target.Rarity]
	}
	if math.IsNaN(float64(value)) || math.IsInf(float64(value), 0) || value < 0 || value >= 4294967296 {
		return 0, 0, fmt.Errorf("paid upgrade: invalid destruction bonus %v", value)
	}
	return t.DisjointBonusItem, uint32(value), nil
}

// DestructionColorless resolves the base colorless-cube reward for a
// destroyed paid-upgrade target from etc/disjoint.etc via DisjointEquipment.
// The blueprint's DestructionBonus only returns [disjoint bonus item]; the
// official-style colorless drop is the no-element cube row (3037) with the
// level-group [cube creation const] formula.
func (c *UpgradeTicketCatalog) DestructionColorless(template uint32) (DisjointReward, error) {
	if c == nil || c.archive == nil {
		return DisjointReward{}, fmt.Errorf("paid upgrade: catalog unavailable")
	}
	source, err := c.EquipmentScript(template)
	if err != nil {
		return DisjointReward{}, err
	}
	c.mu.Lock()
	rule, err := ReadScript(c.archive, "etc/disjoint.etc")
	c.mu.Unlock()
	if err != nil {
		return DisjointReward{}, err
	}
	g := Gameplay{
		Rules: map[string]Script{rule.Path: rule},
		Items: map[uint32]Item{template: {ID: template, Source: source}},
	}
	reward, err := g.DisjointEquipment(template)
	if err != nil {
		return DisjointReward{}, fmt.Errorf("paid upgrade: destruction colorless: %w", err)
	}
	if reward.Template == 0 || reward.Count == 0 {
		return DisjointReward{}, fmt.Errorf("paid upgrade: destruction colorless is empty")
	}
	return reward, nil
}

func validatePaidTargetEquipment(equip Script, mode UpgradeMode) error {
	for _, tag := range []string{"[impossible upgrade]", "[impossible reinforce]", "[impossible amplification]"} {
		if mode != UpgradeModeAmplify && tag == "[impossible amplification]" {
			continue // PvfPaidUpgrade.Require: mode==1 || text != "[impossible amplification]"
		}
		if _, ok := paidSectionValues(equip.Cells, tag); ok {
			return fmt.Errorf("paid upgrade: target equipment is marked %s", tag)
		}
	}
	if vals, ok := paidSectionValues(equip.Cells, "[impossible contents]"); ok {
		for _, t := range vals {
			if t.Type != 6 {
				continue
			}
			name := strings.ToLower(strings.Trim(strings.TrimSpace(t.Text), "[] "))
			switch name {
			case "upgrade", "reinforce":
				if mode == UpgradeModeReinforce {
					return fmt.Errorf("paid upgrade: target equipment [impossible contents] contains %s", name)
				}
			case "amplify upgrade":
				if mode == UpgradeModeAmplify {
					return fmt.Errorf("paid upgrade: target equipment [impossible contents] contains %s", name)
				}
			}
		}
	}
	return nil
}

var paidEquipmentTypes = []string{
	"[weapon]", "", "[coat]", "[pants]", "[shoulder]", "[waist]", "[shoes]",
	"[amulet]", "[wrist]", "[ring]", "[support]", "[magic stone]", "[earring]",
}

func paidEquipmentTypeIndex(equipType string) int {
	for i, t := range paidEquipmentTypes {
		if t != "" && t == equipType {
			return i
		}
	}
	return -1
}

func paidGoldQuote(t *PaidUpgradeTable, level byte, target EquipmentRule) (uint32, error) {
	lvl := int(level)
	if lvl < 0 || lvl > 30 {
		return 0, fmt.Errorf("paid upgrade: level %d out of range", lvl)
	}
	high := target.MinimumLevel >= 96
	var cost float32
	if high {
		index := target.MinimumLevel - 96
		if index < 0 || index >= len(t.Costs100) {
			return 0, fmt.Errorf("paid upgrade: cost100 index %d unavailable", index)
		}
		cost = t.Costs100[index]
	} else {
		if target.MinimumLevel < 0 || target.MinimumLevel >= len(t.Costs) {
			return 0, fmt.Errorf("paid upgrade: cost index %d unavailable", target.MinimumLevel)
		}
		cost = t.Costs[target.MinimumLevel]
	}
	typeIndex := paidEquipmentTypeIndex(target.Type)
	if typeIndex < 0 || typeIndex >= len(t.TypeWeights) {
		return 0, fmt.Errorf("paid upgrade: type weight %d unavailable", typeIndex)
	}
	if target.Rarity < 0 || target.Rarity > 8 {
		return 0, fmt.Errorf("paid upgrade: rarity %d out of range", target.Rarity)
	}
	rarityWeight := t.RarityWeights[target.Rarity]
	if high {
		rarityWeight = t.Rarity100Weights[target.Rarity]
	}
	// Exact float32 operation order from PvfPaidUpgrade.Require:
	// Cost[target.MinimumLevel] * Type[typeIndex], then rarity weight, then
	// LevelWeights[min(level,18)][weapon?0:1].
	f := cost * t.TypeWeights[typeIndex]
	price := uint32(f + 0.5)
	price = uint32(float32(price)*rarityWeight + 0.5)
	levelWeight := float32(1)
	if len(t.LevelWeights) > 0 {
		want := lvl
		if want > 18 {
			want = 18
		}
		found := false
		for _, lw := range t.LevelWeights {
			if lw.level == want {
				idx := 1
				if typeIndex == 0 {
					idx = 0
				}
				levelWeight = lw.weights[idx]
				found = true
				break
			}
		}
		if !found {
			return 0, fmt.Errorf("paid upgrade: level weight %d missing", want)
		}
	}
	return uint32(float32(price)*levelWeight + 0.5), nil
}
