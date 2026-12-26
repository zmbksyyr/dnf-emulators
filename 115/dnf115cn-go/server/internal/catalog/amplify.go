package catalog

import (
	"fmt"
	"math"
	"math/rand"
	"strings"
	"sync"

	"dnflocal/internal/pvf"
)

// AmplifyBook is one row of etc/amplifyitem.etc. The option and item ids are
// the unmodified source values; Kind is the section tag that owned the row.
type AmplifyBook struct {
	Item   uint32 `json:"item"`
	Kind   string `json:"kind"`
	Option string `json:"option"`
	Count  uint32 `json:"count"`
	Limit  *int32 `json:"limit,omitempty"`
}

// AmplifyLevel is one entry in a book's [amplification random value] block.
type AmplifyLevel struct {
	Level  byte  `json:"level"`
	Weight int64 `json:"weight"`
}

// Amplification is the runtime view of etc/amplifyitem.etc and the PVF lists
// needed to resolve enhancement books and equipment. All gameplay numbers are
// read from the source PVF; only section names and the equipment-type guard
// are protocol/blueprint vocabulary.
type Amplification struct {
	Source                pvf.ArchiveSnapshot    `json:"source"`
	MinimumEquipmentLevel int32                  `json:"minimum_equipment_level"`
	OptionNames           map[int]string         `json:"option_names"`
	BaseValues            map[string]float64     `json:"base_values"`
	RarityNames           []string               `json:"rarity_names"`
	RarityWeights         map[string]float64     `json:"rarity_weights"`
	Books                 map[uint32]AmplifyBook `json:"books"`
	StackablePaths        map[uint32]string      `json:"-"`
	EquipmentPaths        map[uint32]string      `json:"-"`

	archive    *pvf.Archive
	mu         sync.Mutex
	bookCache  map[uint32]Script
	equipCache map[uint32]Script
}

const (
	AmplifyKindInvest      = "[invest option]"
	AmplifyKindReinvest    = "[reinvest option]"
	AmplifyKindRandom      = "[random invest upgrade option]"
	AmplifyKindMultiRandom = "[multi item random invest upgrade option]"
)

// amplifiableEquipmentTypes mirrors the amplification guard in the C#
// PvfAmplificationCatalog blueprint. The PVF provides the actual equipment
// type per template; this set only decides whether that type can be amplified.
var amplifiableEquipmentTypes = map[string]bool{
	"[weapon]":      true,
	"[coat]":        true,
	"[pants]":       true,
	"[shoulder]":    true,
	"[waist]":       true,
	"[shoes]":       true,
	"[amulet]":      true,
	"[wrist]":       true,
	"[ring]":        true,
	"[support]":     true,
	"[magic stone]": true,
	"[earring]":     true,
}

// ImportAmplification parses etc/amplifyitem.etc and the item indexes from an
// already opened PVF archive. The archive must have been opened with a byte
// limit large enough for the 852 MB Script.inner.pvf (see pvf.Options.MaxBytes).
func ImportAmplification(a *pvf.Archive) (Amplification, error) {
	if a == nil {
		return Amplification{}, fmt.Errorf("amplification: nil PVF archive")
	}
	out := Amplification{
		Source:         a.Snapshot(),
		OptionNames:    map[int]string{},
		BaseValues:     map[string]float64{},
		RarityWeights:  map[string]float64{},
		Books:          map[uint32]AmplifyBook{},
		StackablePaths: map[uint32]string{},
		EquipmentPaths: map[uint32]string{},
		archive:        a,
		bookCache:      map[uint32]Script{},
		equipCache:     map[uint32]Script{},
	}
	script, err := ReadScript(a, "etc/amplifyitem.etc")
	if err != nil {
		return Amplification{}, fmt.Errorf("amplification: read etc/amplifyitem.etc: %w", err)
	}

	// [option mapping table] contains alternating (name string, int option id)
	// cells. The numeric ids are the request option values (0..6 in 56.5).
	optionCells := section(script.Cells, "[option mapping table]")
	if len(optionCells) == 0 || len(optionCells)%2 != 0 {
		return Amplification{}, fmt.Errorf("amplification: invalid [option mapping table] (%d cells)", len(optionCells))
	}
	for i := 0; i < len(optionCells); i += 2 {
		name, err := amplTokenText(optionCells[i])
		if err != nil {
			return Amplification{}, fmt.Errorf("amplification: [option mapping table] cell %d: %w", i, err)
		}
		id64, err := amplTokenInt(optionCells[i+1])
		if err != nil || id64 < 0 || id64 > 255 {
			return Amplification{}, fmt.Errorf("amplification: [option mapping table] cell %d: invalid option id", i+1)
		}
		id := int(id64)
		if _, exists := out.OptionNames[id]; exists {
			return Amplification{}, fmt.Errorf("amplification: duplicate option mapping id %d", id)
		}
		out.OptionNames[id] = name
	}
	if len(out.OptionNames) == 0 {
		return Amplification{}, fmt.Errorf("amplification: empty [option mapping table]")
	}

	// [option data] rows are (attribute name, unknown constant, base value).
	// The first cell names the attribute and the third cell is the base used
	// before multiplying by the rarity weight.
	optionData := section(script.Cells, "[option data]")
	if len(optionData) == 0 || len(optionData)%3 != 0 {
		return Amplification{}, fmt.Errorf("amplification: invalid [option data] (%d cells)", len(optionData))
	}
	for i := 0; i < len(optionData); i += 3 {
		name, err := amplTokenText(optionData[i])
		if err != nil {
			return Amplification{}, fmt.Errorf("amplification: [option data] cell %d: %w", i, err)
		}
		base, err := amplTokenFloat(optionData[i+2])
		if err != nil {
			return Amplification{}, fmt.Errorf("amplification: [option data] base for %q: %w", name, err)
		}
		if _, dup := out.BaseValues[name]; dup {
			return Amplification{}, fmt.Errorf("amplification: duplicate option data %q", name)
		}
		out.BaseValues[name] = base
	}
	if len(out.BaseValues) == 0 {
		return Amplification{}, fmt.Errorf("amplification: empty [option data]")
	}

	// [rarity weight] is (rarity name, multiplier) in index order. The
	// equipment script's [rarity] integer indexes this slice.
	rarityCells := section(script.Cells, "[rarity weight]")
	if len(rarityCells) == 0 || len(rarityCells)%2 != 0 {
		return Amplification{}, fmt.Errorf("amplification: invalid [rarity weight] (%d cells)", len(rarityCells))
	}
	for i := 0; i < len(rarityCells); i += 2 {
		name, err := amplTokenText(rarityCells[i])
		if err != nil {
			return Amplification{}, fmt.Errorf("amplification: [rarity weight] cell %d: %w", i, err)
		}
		weight, err := amplTokenFloat(rarityCells[i+1])
		if err != nil {
			return Amplification{}, fmt.Errorf("amplification: [rarity weight] %q: %w", name, err)
		}
		if _, dup := out.RarityWeights[name]; dup {
			return Amplification{}, fmt.Errorf("amplification: duplicate rarity weight %q", name)
		}
		out.RarityNames = append(out.RarityNames, name)
		out.RarityWeights[name] = weight
	}
	if len(out.RarityNames) <= 2 {
		return Amplification{}, fmt.Errorf("amplification: [rarity weight] has only %d entries", len(out.RarityNames))
	}

	levelCells := section(script.Cells, "[equip level const]")
	if len(levelCells) != 1 {
		return Amplification{}, fmt.Errorf("amplification: invalid [equip level const] (%d cells)", len(levelCells))
	}
	minimum, err := amplTokenInt(levelCells[0])
	if err != nil || minimum < 0 {
		return Amplification{}, fmt.Errorf("amplification: invalid [equip level const] value")
	}
	out.MinimumEquipmentLevel = int32(minimum)

	// Build book index from the four book sections. Values are token cells:
	//   [invest option]                       = option, item, count
	//   [reinvest option]                     = option, item, count, extra limit
	//   [random invest upgrade option]        = option, item, count
	//   [multi item random invest ...]        = option, item, count
	bookSections := []struct {
		tag      string
		width    int
		hasLimit bool
	}{
		{AmplifyKindInvest, 3, false},
		{AmplifyKindReinvest, 4, true},
		{AmplifyKindRandom, 3, false},
		{AmplifyKindMultiRandom, 3, false},
	}
	for _, bs := range bookSections {
		cells := section(script.Cells, bs.tag)
		if len(cells) == 0 || len(cells)%bs.width != 0 {
			return Amplification{}, fmt.Errorf("amplification: invalid %s (%d cells)", bs.tag, len(cells))
		}
		for i := 0; i < len(cells); i += bs.width {
			option, err := amplTokenText(cells[i])
			if err != nil {
				return Amplification{}, fmt.Errorf("amplification: %s row %d option: %w", bs.tag, i/bs.width, err)
			}
			item64, err := amplTokenInt(cells[i+1])
			if err != nil || item64 <= 0 || item64 > math.MaxUint32 {
				return Amplification{}, fmt.Errorf("amplification: %s row %d invalid item id", bs.tag, i/bs.width)
			}
			count64, err := amplTokenInt(cells[i+2])
			if err != nil || count64 <= 0 || count64 > math.MaxUint32 {
				return Amplification{}, fmt.Errorf("amplification: %s row %d invalid count", bs.tag, i/bs.width)
			}
			item := uint32(item64)
			if item == 0 || item == math.MaxUint32 {
				return Amplification{}, fmt.Errorf("amplification: %s row %d item id %d is invalid", bs.tag, i/bs.width, item)
			}
			// The 56.5 etc/amplifyitem.etc contains a repeated reinvest row for
			// item 10329594 (identical fields). The C# catalog indexes by item
			// id, so the later row wins; do not reject valid source duplicates.
			book := AmplifyBook{Item: item, Kind: bs.tag, Option: option, Count: uint32(count64)}
			if bs.hasLimit {
				limit64, err := amplTokenInt(cells[i+3])
				if err != nil || limit64 < math.MinInt32 || limit64 > math.MaxInt32 {
					return Amplification{}, fmt.Errorf("amplification: %s row %d invalid limit", bs.tag, i/bs.width)
				}
				limit := int32(limit64)
				book.Limit = &limit
			}
			out.Books[item] = book
		}
	}
	if len(out.Books) == 0 {
		return Amplification{}, fmt.Errorf("amplification: no book rows parsed")
	}

	// A request option must both have a mapping-table name and a base value;
	// the C# blueprint rejects a mapping table with no matching data row.
	matched := false
	for _, name := range out.OptionNames {
		if _, ok := out.BaseValues[name]; ok {
			matched = true
			break
		}
	}
	if !matched {
		return Amplification{}, fmt.Errorf("amplification: [option mapping table] has no [option data] match")
	}

	stackRaw, err := a.Tokens("list/stackable.lst")
	if err != nil {
		return Amplification{}, fmt.Errorf("amplification: read list/stackable.lst: %w", err)
	}
	out.StackablePaths, err = IndexedPaths(stackRaw)
	if err != nil {
		return Amplification{}, fmt.Errorf("amplification: index list/stackable.lst: %w", err)
	}
	equipRaw, err := a.Tokens("list/equipment.lst")
	if err != nil {
		return Amplification{}, fmt.Errorf("amplification: read list/equipment.lst: %w", err)
	}
	out.EquipmentPaths, err = IndexedPaths(equipRaw)
	if err != nil {
		return Amplification{}, fmt.Errorf("amplification: index list/equipment.lst: %w", err)
	}
	return out, nil
}

// Option resolves an option value (1..4 for a normal amplification request)
// to its attribute name and verifies that a base value exists.
func (a *Amplification) Option(option byte) (string, error) {
	if a == nil {
		return "", fmt.Errorf("amplification: catalog unavailable")
	}
	name, ok := a.OptionNames[int(option)]
	if !ok || name == "" {
		return "", fmt.Errorf("unknown amplification option %d", option)
	}
	if _, ok := a.BaseValues[name]; !ok {
		return "", fmt.Errorf("amplification option %d (%s) has no base value", option, name)
	}
	return name, nil
}

// Find looks a stackable id up in the book tables.
func (a *Amplification) Find(item uint32) (AmplifyBook, bool, error) {
	if a == nil {
		return AmplifyBook{}, false, fmt.Errorf("amplification: catalog unavailable")
	}
	book, ok := a.Books[item]
	return book, ok, nil
}

// BookScript resolves and decodes the item's stackable script from the PVF.
func (a *Amplification) BookScript(item uint32) (Script, error) {
	if a == nil || a.archive == nil {
		return Script{}, fmt.Errorf("stackable %d: catalog unavailable", item)
	}
	path, ok := a.StackablePaths[item]
	if !ok {
		return Script{}, fmt.Errorf("stackable %d is not in list/stackable.lst", item)
	}
	a.mu.Lock()
	defer a.mu.Unlock()
	if s, ok := a.bookCache[item]; ok {
		return s, nil
	}
	s, err := ReadScript(a.archive, path)
	if err != nil {
		return Script{}, fmt.Errorf("read stackable %d (%s): %w", item, path, err)
	}
	a.bookCache[item] = s
	return s, nil
}

// EquipmentScript resolves and decodes an equipment template's .equ script.
func (a *Amplification) EquipmentScript(item uint32) (Script, error) {
	if a == nil || a.archive == nil {
		return Script{}, fmt.Errorf("equipment %d: catalog unavailable", item)
	}
	path, ok := a.EquipmentPaths[item]
	if !ok {
		return Script{}, fmt.Errorf("equipment %d is not in list/equipment.lst", item)
	}
	a.mu.Lock()
	defer a.mu.Unlock()
	if s, ok := a.equipCache[item]; ok {
		return s, nil
	}
	s, err := ReadScript(a.archive, path)
	if err != nil {
		return Script{}, fmt.Errorf("read equipment %d (%s): %w", item, path, err)
	}
	a.equipCache[item] = s
	return s, nil
}

// RequireAmplifiable checks that template is an equipment item whose PVF
// type is in the ampifiable set, whose minimum level meets [equip level const],
// whose rarity has a weight row, and whose requested option is mapped. It
// returns the rarity name (which indexes [rarity weight]) and the parsed
// equipment script.
func (a *Amplification) RequireAmplifiable(template uint32, option byte) (string, Script, error) {
	if _, err := a.Option(option); err != nil {
		return "", Script{}, err
	}
	script, err := a.EquipmentScript(template)
	if err != nil {
		return "", Script{}, fmt.Errorf("target item %d is not equipment", template)
	}
	typeCells := section(script.Cells, "[equipment type]")
	if len(typeCells) == 0 {
		return "", Script{}, fmt.Errorf("target item %d has no [equipment type]", template)
	}
	kind, err := amplTokenText(typeCells[0])
	if err != nil || !amplifiableEquipmentTypes[kind] {
		return "", Script{}, fmt.Errorf("target item %d type %q is not amplifiable", template, kind)
	}
	minCells := section(script.Cells, "[minimum level]")
	if len(minCells) != 1 {
		return "", Script{}, fmt.Errorf("target item %d has no [minimum level]", template)
	}
	minLevel, err := amplTokenInt(minCells[0])
	if err != nil {
		return "", Script{}, fmt.Errorf("target item %d minimum level: %w", template, err)
	}
	if int32(minLevel) < a.MinimumEquipmentLevel {
		return "", Script{}, fmt.Errorf("target item %d level %d is below amplification minimum %d", template, minLevel, a.MinimumEquipmentLevel)
	}
	rarityCells := section(script.Cells, "[rarity]")
	if len(rarityCells) != 1 {
		return "", Script{}, fmt.Errorf("target item %d has no [rarity]", template)
	}
	rarityID, err := amplTokenInt(rarityCells[0])
	if err != nil || rarityID < 2 || rarityID >= int64(len(a.RarityNames)) {
		return "", Script{}, fmt.Errorf("target item %d rarity %d is not amplifiable", template, rarityID)
	}
	rarity := a.RarityNames[int(rarityID)]
	if _, ok := a.RarityWeights[rarity]; !ok {
		return "", Script{}, fmt.Errorf("target item %d rarity %q has no weight", template, rarity)
	}
	return rarity, script, nil
}

// InitialValue computes the starting value for an option and rarity:
// base value * rarity weight, truncated to uint16 after checking bounds.
func (a *Amplification) InitialValue(option byte, rarity string) (uint16, error) {
	name, err := a.Option(option)
	if err != nil {
		return 0, err
	}
	base, ok := a.BaseValues[name]
	if !ok {
		return 0, fmt.Errorf("no base value for option %d (%s)", option, name)
	}
	weight, ok := a.RarityWeights[rarity]
	if !ok {
		return 0, fmt.Errorf("no rarity weight for %q", rarity)
	}
	value := base * weight
	if math.IsNaN(value) || math.IsInf(value, 0) || value <= 0 || value > math.MaxUint16 {
		return 0, fmt.Errorf("amplification initial value out of range: base=%g weight=%g", base, weight)
	}
	return uint16(value), nil
}

// RandomLevels parses [amplification random value] from a random book script.
// Entries are (level, weight) pairs; levels must be 0..31 and weights > 0.
func RandomLevels(book Script) ([]AmplifyLevel, error) {
	cells := section(book.Cells, "[amplification random value]")
	if len(cells) == 0 {
		return nil, fmt.Errorf("book %s has no [amplification random value]", book.Path)
	}
	if len(cells)%2 != 0 {
		return nil, fmt.Errorf("book %s has malformed [amplification random value]", book.Path)
	}
	levels := make([]AmplifyLevel, 0, len(cells)/2)
	for i := 0; i < len(cells); i += 2 {
		level64, err := amplTokenInt(cells[i])
		if err != nil || level64 < 0 || level64 > 31 {
			return nil, fmt.Errorf("book %s random level %d is invalid", book.Path, i/2)
		}
		weight64, err := amplTokenInt(cells[i+1])
		if err != nil || weight64 <= 0 {
			return nil, fmt.Errorf("book %s random weight %d is invalid", book.Path, i/2)
		}
		levels = append(levels, AmplifyLevel{Level: byte(level64), Weight: weight64})
	}
	if len(levels) == 0 {
		return nil, fmt.Errorf("book %s has empty [amplification random value]", book.Path)
	}
	return levels, nil
}

// RollAmplifyLevel picks one level from levels using weight-proportional
// selection. The RNG is supplied by the caller so tests can fix the outcome.
func RollAmplifyLevel(levels []AmplifyLevel, rng *rand.Rand) (byte, error) {
	if len(levels) == 0 {
		return 0, fmt.Errorf("empty amplification level distribution")
	}
	if rng == nil {
		return 0, fmt.Errorf("nil amplification rng")
	}
	var total int64
	for _, l := range levels {
		if l.Weight <= 0 {
			return 0, fmt.Errorf("non-positive amplification weight at level %d", l.Level)
		}
		if total > math.MaxInt64-l.Weight {
			return 0, fmt.Errorf("amplification weights overflow")
		}
		total += l.Weight
	}
	pick := rng.Int63n(total)
	for _, l := range levels {
		if pick < l.Weight {
			return l.Level, nil
		}
		pick -= l.Weight
	}
	return levels[len(levels)-1].Level, nil
}

func amplTokenText(t pvf.Token) (string, error) {
	if t.Type != 6 || t.Text == "" {
		return "", fmt.Errorf("expected text token, got type=%d value=%d text=%q", t.Type, t.Value, t.Text)
	}
	return t.Text, nil
}

func amplTokenInt(t pvf.Token) (int64, error) {
	switch t.Type {
	case 0:
		return int64(t.Value), nil
	case 2:
		f := float64(t.Number)
		if math.Trunc(f) != f || f < -1<<62 || f > 1<<62 {
			return 0, fmt.Errorf("non-integer numeric token %v", t.Number)
		}
		return int64(f), nil
	default:
		return 0, fmt.Errorf("expected integer token, got type=%d value=%d text=%q", t.Type, t.Value, t.Text)
	}
}

func amplTokenFloat(t pvf.Token) (float64, error) {
	switch t.Type {
	case 0:
		return float64(t.Value), nil
	case 2:
		return float64(t.Number), nil
	default:
		return 0, fmt.Errorf("expected numeric token, got type=%d value=%d text=%q", t.Type, t.Value, t.Text)
	}
}

// SectionTokens returns the cells of a named script section so handlers can
// inspect book metadata such as [stackable type] and [expiration date] without
// duplicating the catalog token machinery.
func SectionTokens(s Script, tag string) []pvf.Token {
	return section(s.Cells, tag)
}

// OptionLabel returns the canonical option name with surrounding brackets
// stripped, useful for diagnostics without changing the source spelling.
func OptionLabel(name string) string {
	return strings.TrimSuffix(strings.TrimPrefix(name, "["), "]")
}
