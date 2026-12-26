package catalog

import (
	"fmt"
	"math"
	"strings"
	"sync"
	"time"

	"dnflocal/internal/pvf"
)

// ForgeScriptPath is the CN115 forging table read by op430 forging.
const ForgeScriptPath = "etc/upgrade_separate.etc"

const (
	forgeFixedTicketTag = "[equipment separate reinforcement ticket]"
	PortableForgeAction = "[portable genuine damage upgrade upgrede]"
)

// ForgeLevel is one row of [table] in etc/upgrade_separate.etc. The first four
// columns are the source stat weights; the op430 path only uses SuccessWeight
// and MaterialWeight.
type ForgeLevel struct {
	StatColumns    [4]float32 `json:"stat_columns"`
	SuccessWeight  int        `json:"success_weight"`
	MaterialWeight float32    `json:"material_weight"`
}

// ForgeMaterial is one (grade, item, base_count) triple from the grade tables.
type ForgeMaterial struct {
	Item      uint32 `json:"item"`
	BaseCount int    `json:"base_count"`
}

// ForgeQuote is the source-derived material cost and success weight for the
// target's current forging level.
type ForgeQuote struct {
	Item          uint32 `json:"item"`
	Count         uint32 `json:"count"`
	SuccessWeight int    `json:"success_weight"`
}

// ForgeEquipmentRule holds the equipment guard fields used by forging.
type ForgeEquipmentRule struct {
	Template     uint32 `json:"template"`
	Type         string `json:"type"`
	MinimumLevel int    `json:"minimum_level"`
	Rarity       int    `json:"rarity"`
	Grade        int    `json:"grade"`
	AllowsWeapon bool   `json:"allows_weapon"`
}

// ForgeFixedRule is the parsed [equipment separate reinforcement ticket]
// rule. Weight is percent*100, matching PvfForgingTicket / Cn110ForgingTicket.
type ForgeFixedRule struct {
	Level        byte `json:"level"`
	Percent      int  `json:"percent"`
	Weight       int  `json:"weight"`
	MinEquipment int  `json:"min_equipment"`
	MaxEquipment int  `json:"max_equipment"`
}

// ForgePortableRule is the parsed [portable genuine damage upgrade upgrede]
// rule. Level is the target level (current+1); Weight is the current level's
// SuccessWeight.
type ForgePortableRule struct {
	Level        byte `json:"level"`
	Weight       int  `json:"weight"`
	MinEquipment int  `json:"min_equipment"`
	MaxEquipment int  `json:"max_equipment"`
}

// ForgeCatalog is the runtime view of etc/upgrade_separate.etc plus the PVF
// list indexes needed to read stackable tickets/portables and equipment.
type ForgeCatalog struct {
	Source              pvf.ArchiveSnapshot   `json:"source"`
	Maximum             int                   `json:"maximum"`
	Levels              []ForgeLevel          `json:"levels"`
	GradeMaterials      map[int]ForgeMaterial `json:"grade_materials"`
	ModernMaterials     map[int]ForgeMaterial `json:"modern_materials"`
	RarityWeights       []float32             `json:"rarity_weights"`
	ModernRarityWeights []float32             `json:"modern_rarity_weights"`

	archive        *pvf.Archive
	stackablePaths map[uint32]string
	equipmentPaths map[uint32]string
	mu             sync.Mutex
	stackCache     map[uint32]Script
	equipCache     map[uint32]Script
}

// ImportForgeCatalog parses etc/upgrade_separate.etc and the item list indexes
// from an already opened PVF archive.
func ImportForgeCatalog(a *pvf.Archive) (*ForgeCatalog, error) {
	if a == nil {
		return nil, fmt.Errorf("forge: nil PVF archive")
	}
	script, err := ReadScript(a, ForgeScriptPath)
	if err != nil {
		return nil, fmt.Errorf("forge: read %s: %w", ForgeScriptPath, err)
	}
	fields, err := splitForgeFields(script.Cells)
	if err != nil {
		return nil, err
	}
	required := func(tag string) ([]pvf.Token, error) {
		cells, ok := fields[tag]
		if !ok || len(cells) == 0 {
			return nil, fmt.Errorf("forge: missing field %s", tag)
		}
		return cells, nil
	}

	maxCells, err := required("[separate upgrade max]")
	if err != nil {
		return nil, err
	}
	if len(maxCells) != 1 {
		return nil, fmt.Errorf("forge: invalid forging maximum")
	}
	max64, err := amplTokenInt(maxCells[0])
	if err != nil || max64 < 1 || max64 > 127 {
		return nil, fmt.Errorf("forge: invalid forging maximum")
	}
	out := &ForgeCatalog{
		Source:          a.Snapshot(),
		Maximum:         int(max64),
		GradeMaterials:  map[int]ForgeMaterial{},
		ModernMaterials: map[int]ForgeMaterial{},
		archive:         a,
		stackablePaths:  map[uint32]string{},
		equipmentPaths:  map[uint32]string{},
		stackCache:      map[uint32]Script{},
		equipCache:      map[uint32]Script{},
	}

	tableCells, err := required("[table]")
	if err != nil {
		return nil, err
	}
	if len(tableCells) != out.Maximum*6 {
		return nil, fmt.Errorf("forge: expected six columns per level, got %d cells for max %d", len(tableCells), out.Maximum)
	}
	out.Levels = make([]ForgeLevel, out.Maximum)
	for row := 0; row < out.Maximum; row++ {
		cells := tableCells[row*6 : row*6+6]
		var stat [4]float32
		for col := 0; col < 4; col++ {
			v, ferr := amplTokenFloat(cells[col])
			stat[col] = float32(v)
			if ferr != nil || !finiteNonNegative32(stat[col]) {
				return nil, fmt.Errorf("forge: invalid forging level %d stat column %d", row, col)
			}
		}
		weight64, werr := amplTokenInt(cells[4])
		if werr != nil || weight64 < 0 || weight64 > 10000 {
			return nil, fmt.Errorf("forge: invalid forging success weight at level %d", row)
		}
		mw, mwerr := amplTokenFloat(cells[5])
		materialWeight := float32(mw)
		if mwerr != nil || !finiteNonNegative32(materialWeight) {
			return nil, fmt.Errorf("forge: invalid forging material weight at level %d", row)
		}
		out.Levels[row] = ForgeLevel{StatColumns: stat, SuccessWeight: int(weight64), MaterialWeight: materialWeight}
	}

	gradeCells, err := required("[item weights by grade]")
	if err != nil {
		return nil, err
	}
	out.GradeMaterials, err = parseForgeMaterials(gradeCells)
	if err != nil {
		return nil, fmt.Errorf("forge: [item weights by grade]: %w", err)
	}
	modernCells, err := required("[item weights by grade 100lv]")
	if err != nil {
		return nil, err
	}
	out.ModernMaterials, err = parseForgeMaterials(modernCells)
	if err != nil {
		return nil, fmt.Errorf("forge: [item weights by grade 100lv]: %w", err)
	}
	rarityCells, err := required("[item weights by rarity]")
	if err != nil {
		return nil, err
	}
	out.RarityWeights, err = parseForgeWeights(rarityCells)
	if err != nil {
		return nil, fmt.Errorf("forge: [item weights by rarity]: %w", err)
	}
	modernRarityCells, err := required("[item weights by rarity 100lv]")
	if err != nil {
		return nil, err
	}
	out.ModernRarityWeights, err = parseForgeWeights(modernRarityCells)
	if err != nil {
		return nil, fmt.Errorf("forge: [item weights by rarity 100lv]: %w", err)
	}

	stackRaw, err := a.Tokens("list/stackable.lst")
	if err != nil {
		return nil, fmt.Errorf("forge: read list/stackable.lst: %w", err)
	}
	out.stackablePaths, err = IndexedPaths(stackRaw)
	if err != nil {
		return nil, fmt.Errorf("forge: index list/stackable.lst: %w", err)
	}
	equipRaw, err := a.Tokens("list/equipment.lst")
	if err != nil {
		return nil, fmt.Errorf("forge: read list/equipment.lst: %w", err)
	}
	out.equipmentPaths, err = IndexedPaths(equipRaw)
	if err != nil {
		return nil, fmt.Errorf("forge: index list/equipment.lst: %w", err)
	}
	return out, nil
}

func splitForgeFields(cells []pvf.Token) (map[string][]pvf.Token, error) {
	fields := map[string][]pvf.Token{}
	for i := 0; i < len(cells); i++ {
		t := cells[i]
		if t.Type != 3 || strings.HasPrefix(t.Text, "[/") {
			continue
		}
		name := t.Text
		if name == "" || name == "[" || name == "]" {
			continue
		}
		if _, ok := fields[name]; ok {
			return nil, fmt.Errorf("forge: duplicate forging field %s", name)
		}
		j := i + 1
		for j < len(cells) && cells[j].Type != 3 {
			j++
		}
		fields[name] = cells[i+1 : j]
		i = j - 1
	}
	return fields, nil
}

func parseForgeMaterials(cells []pvf.Token) (map[int]ForgeMaterial, error) {
	if len(cells)%3 != 0 {
		return nil, fmt.Errorf("invalid material rows")
	}
	out := map[int]ForgeMaterial{}
	for i := 0; i < len(cells); i += 3 {
		grade64, err := amplTokenInt(cells[i])
		item64, ierr := amplTokenInt(cells[i+1])
		base64, berr := amplTokenInt(cells[i+2])
		if err != nil || grade64 < 1 || grade64 > math.MaxInt32 || ierr != nil || item64 <= 0 || item64 > math.MaxInt32 || berr != nil || base64 < 1 || base64 > math.MaxInt32 {
			return nil, fmt.Errorf("invalid material row %d", i/3)
		}
		grade := int(grade64)
		if _, exists := out[grade]; exists {
			return nil, fmt.Errorf("duplicate material grade %d", grade)
		}
		out[grade] = ForgeMaterial{Item: uint32(item64), BaseCount: int(base64)}
	}
	if len(out) == 0 {
		return nil, fmt.Errorf("empty material rows")
	}
	return out, nil
}

func parseForgeWeights(cells []pvf.Token) ([]float32, error) {
	out := make([]float32, len(cells))
	for i, t := range cells {
		v, err := amplTokenFloat(t)
		f := float32(v)
		if err != nil || !finiteNonNegative32(f) {
			return nil, fmt.Errorf("invalid rarity weight %d", i)
		}
		out[i] = f
	}
	if len(out) == 0 {
		return nil, fmt.Errorf("empty rarity weights")
	}
	return out, nil
}

func finiteNonNegative32(v float32) bool {
	return !math.IsNaN(float64(v)) && !math.IsInf(float64(v), 0) && v >= 0
}

// StackableScript resolves and decodes a stackable script, cached by template.
func (c *ForgeCatalog) StackableScript(item uint32) (Script, error) {
	if c == nil || c.archive == nil {
		return Script{}, fmt.Errorf("forge: catalog unavailable")
	}
	path, ok := c.stackablePaths[item]
	if !ok {
		return Script{}, fmt.Errorf("stackable %d is not in list/stackable.lst", item)
	}
	c.mu.Lock()
	defer c.mu.Unlock()
	if s, ok := c.stackCache[item]; ok {
		return s, nil
	}
	s, err := ReadScript(c.archive, path)
	if err != nil {
		return Script{}, err
	}
	c.stackCache[item] = s
	return s, nil
}

// EquipmentScript resolves and decodes an equipment script, cached by template.
func (c *ForgeCatalog) EquipmentScript(item uint32) (Script, error) {
	if c == nil || c.archive == nil {
		return Script{}, fmt.Errorf("forge: catalog unavailable")
	}
	path, ok := c.equipmentPaths[item]
	if !ok {
		return Script{}, fmt.Errorf("equipment %d is not in list/equipment.lst", item)
	}
	c.mu.Lock()
	defer c.mu.Unlock()
	if s, ok := c.equipCache[item]; ok {
		return s, nil
	}
	s, err := ReadScript(c.archive, path)
	if err != nil {
		return Script{}, err
	}
	c.equipCache[item] = s
	return s, nil
}

// HasStackable reports whether item exists in list/stackable.lst.
func (c *ForgeCatalog) HasStackable(item uint32) bool {
	if c == nil {
		return false
	}
	_, ok := c.stackablePaths[item]
	return ok
}

// EquipmentForgeRule reads equipment type, minimum level, rarity and grade for
// forging eligibility, plus the weapon/[impossible contents] guard.
func (c *ForgeCatalog) EquipmentForgeRule(template uint32) (ForgeEquipmentRule, error) {
	script, err := c.EquipmentScript(template)
	if err != nil {
		return ForgeEquipmentRule{}, fmt.Errorf("target is not equipment: %w", err)
	}
	typeCells := section(script.Cells, "[equipment type]")
	if len(typeCells) < 1 || typeCells[0].Type != 6 {
		return ForgeEquipmentRule{}, fmt.Errorf("target equipment type missing")
	}
	minCells := section(script.Cells, "[minimum level]")
	if len(minCells) != 1 {
		return ForgeEquipmentRule{}, fmt.Errorf("target equipment minimum level missing")
	}
	minLv, err := amplTokenInt(minCells[0])
	if err != nil || minLv < 0 || minLv > math.MaxInt32 {
		return ForgeEquipmentRule{}, fmt.Errorf("target equipment minimum level invalid")
	}
	rarCells := section(script.Cells, "[rarity]")
	if len(rarCells) != 1 {
		return ForgeEquipmentRule{}, fmt.Errorf("target equipment rarity missing")
	}
	rar, err := amplTokenInt(rarCells[0])
	if err != nil || rar < 0 || rar > math.MaxInt32 {
		return ForgeEquipmentRule{}, fmt.Errorf("target equipment rarity invalid")
	}
	gradeCells := section(script.Cells, "[grade]")
	if len(gradeCells) != 1 {
		return ForgeEquipmentRule{}, fmt.Errorf("target equipment grade missing")
	}
	grade, err := amplTokenInt(gradeCells[0])
	if err != nil || grade < 0 || grade > math.MaxInt32 {
		return ForgeEquipmentRule{}, fmt.Errorf("target equipment grade invalid")
	}
	return ForgeEquipmentRule{
		Template:     template,
		Type:         typeCells[0].Text,
		MinimumLevel: int(minLv),
		Rarity:       int(rar),
		Grade:        int(grade),
		AllowsWeapon: forgeAllowsWeapon(script),
	}, nil
}

func forgeAllowsWeapon(script Script) bool {
	typeCells := section(script.Cells, "[equipment type]")
	if len(typeCells) < 1 || typeCells[0].Type != 6 || typeCells[0].Text != "[weapon]" {
		return false
	}
	for _, t := range section(script.Cells, "[impossible contents]") {
		if t.Type == 6 && t.Text == "separate upgrade" {
			return false
		}
	}
	return true
}

// AllowsWeapon reports whether template is a weapon that does not forbid
// forging via [impossible contents] "separate upgrade".
func (c *ForgeCatalog) AllowsWeapon(template uint32) (bool, error) {
	script, err := c.EquipmentScript(template)
	if err != nil {
		return false, err
	}
	return forgeAllowsWeapon(script), nil
}

// Quote returns the forging material and success weight for target at its
// current forging level.
func (c *ForgeCatalog) Quote(target ForgeEquipmentRule, level int) (ForgeQuote, error) {
	if c == nil || len(c.Levels) == 0 {
		return ForgeQuote{}, fmt.Errorf("forge: catalog unavailable")
	}
	if level < 0 || level > c.Maximum {
		return ForgeQuote{}, fmt.Errorf("Forging requires a weapon and a level within the current PVF maximum")
	}
	if !target.AllowsWeapon || !forgeEquipmentTypeIsWeapon(target.Type) {
		return ForgeQuote{}, fmt.Errorf("Forging requires a weapon and a level within the current PVF maximum")
	}
	if level == c.Maximum {
		return ForgeQuote{}, fmt.Errorf("Forging is already at maximum")
	}
	var materials map[int]ForgeMaterial
	var weights []float32
	key := target.Grade
	if target.MinimumLevel >= 96 {
		materials = c.ModernMaterials
		weights = c.ModernRarityWeights
		key = target.MinimumLevel
	} else {
		materials = c.GradeMaterials
		weights = c.RarityWeights
	}
	if target.Rarity < 0 || target.Rarity >= len(weights) {
		return ForgeQuote{}, fmt.Errorf("Missing current forging material rule")
	}
	material, ok := materials[key]
	if !ok {
		return ForgeQuote{}, fmt.Errorf("Missing current forging material rule")
	}
	scaled := (weights[target.Rarity]*c.Levels[level].MaterialWeight + float32(1e-7)) * float32(material.BaseCount)
	if !finiteNonNegative32(scaled) {
		return ForgeQuote{}, fmt.Errorf("invalid forging material count")
	}
	count := uint32(scaled)
	if count < 1 {
		count = 1
	}
	return ForgeQuote{Item: material.Item, Count: count, SuccessWeight: c.Levels[level].SuccessWeight}, nil
}

func forgeEquipmentTypeIsWeapon(t string) bool {
	return t == "[weapon]"
}

// ForgeHasFixedTicket reports whether a stackable script carries the fixed
// forging ticket section (C# checks section presence before parsing values).
func ForgeHasFixedTicket(script Script) bool {
	return hasSection(script.Cells, forgeFixedTicketTag)
}

// ParseFixedForgingTicket parses
// [equipment separate reinforcement ticket] (level, percent, "fixed", -1).
func (c *ForgeCatalog) ParseFixedForgingTicket(script Script) (ForgeFixedRule, error) {
	if c == nil {
		return ForgeFixedRule{}, fmt.Errorf("forge: catalog unavailable")
	}
	cells, ok, err := upgradeSection(script.Cells, forgeFixedTicketTag)
	if err != nil {
		return ForgeFixedRule{}, err
	}
	if !ok {
		return ForgeFixedRule{}, fmt.Errorf("not a fixed forging ticket")
	}
	if len(cells) != 4 {
		return ForgeFixedRule{}, fmt.Errorf("unsupported forging ticket rule")
	}
	level64, err := amplTokenInt(cells[0])
	if err != nil || level64 <= 0 || level64 > int64(c.Maximum) {
		return ForgeFixedRule{}, fmt.Errorf("unsupported forging ticket level")
	}
	percent64, err := amplTokenInt(cells[1])
	if err != nil || percent64 < 0 || percent64 > 100 {
		return ForgeFixedRule{}, fmt.Errorf("unsupported forging ticket percent")
	}
	word, err := amplTokenText(cells[2])
	if err != nil || word != "fixed" {
		return ForgeFixedRule{}, fmt.Errorf("unsupported forging ticket rule")
	}
	tail, err := amplTokenInt(cells[3])
	if err != nil || tail != -1 {
		return ForgeFixedRule{}, fmt.Errorf("unsupported forging ticket rule")
	}
	minLv, maxLv, err := portableItemRange(script)
	if err != nil {
		return ForgeFixedRule{}, err
	}
	return ForgeFixedRule{
		Level:        byte(level64),
		Percent:      int(percent64),
		Weight:       int(percent64) * 100,
		MinEquipment: minLv,
		MaxEquipment: maxLv,
	}, nil
}

// ForgeIsPortable reports whether the first [action type] token is the portable
// forging action tag.
func ForgeIsPortable(script Script) bool {
	cells := section(script.Cells, "[action type]")
	return len(cells) != 0 && cells[0].Type == 6 && cells[0].Text == PortableForgeAction
}

// ParsePortableForging parses the portable forging action and level range.
func (c *ForgeCatalog) ParsePortableForging(script Script, currentLevel int) (ForgePortableRule, error) {
	if c == nil {
		return ForgePortableRule{}, fmt.Errorf("forge: catalog unavailable")
	}
	cells, ok, err := upgradeSection(script.Cells, "[action type]")
	if err != nil {
		return ForgePortableRule{}, err
	}
	if !ok || (len(cells) != 1 && len(cells) != 3) || cells[0].Type != 6 || cells[0].Text != PortableForgeAction {
		return ForgePortableRule{}, fmt.Errorf("Unsupported portable forging action or level")
	}
	if len(cells) == 3 {
		low, lerr := amplTokenInt(cells[1])
		high, herr := amplTokenInt(cells[2])
		if lerr != nil || herr != nil || low < 0 || high < low || int64(currentLevel) < low || int64(currentLevel) > high {
			return ForgePortableRule{}, fmt.Errorf("Unsupported portable forging action or level")
		}
	}
	if currentLevel < 0 || currentLevel >= c.Maximum {
		return ForgePortableRule{}, fmt.Errorf("Forging is already at maximum")
	}
	if currentLevel >= len(c.Levels) {
		return ForgePortableRule{}, fmt.Errorf("Forging is already at maximum")
	}
	minLv, maxLv, err := portableItemRange(script)
	if err != nil {
		return ForgePortableRule{}, err
	}
	return ForgePortableRule{
		Level:        byte(currentLevel + 1),
		Weight:       c.Levels[currentLevel].SuccessWeight,
		MinEquipment: minLv,
		MaxEquipment: maxLv,
	}, nil
}

// CheckConsumableEligibility applies PvfConsumableRules / PvfPortableForging
// eligibility checks for a fixed ticket (ticket=true) or portable forger
// (ticket=false). state212 is the virtual stack state; [56:60] is expiry.
func (c *ForgeCatalog) CheckConsumableEligibility(script Script, ticket bool, charLevel int, job string, growth int, quantity uint32, state212 []byte, now time.Time) error {
	if quantity == 0 {
		return fmt.Errorf("forging material quantity is zero")
	}
	stackType := section(script.Cells, "[stackable type]")
	if len(stackType) < 2 || stackType[0].Type != 6 {
		return fmt.Errorf("invalid stackable identity")
	}
	minLv := 0
	if cells := section(script.Cells, "[minimum level]"); len(cells) != 0 {
		if len(cells) != 1 {
			return fmt.Errorf("invalid minimum level")
		}
		n, err := amplTokenInt(cells[0])
		if err != nil || n < 0 {
			return fmt.Errorf("invalid minimum level")
		}
		minLv = int(n)
	}
	if charLevel < minLv {
		return fmt.Errorf("character level %d below forging item minimum %d", charLevel, minLv)
	}
	if len(state212) == 212 {
		exp := uint32(state212[56]) | uint32(state212[57])<<8 | uint32(state212[58])<<16 | uint32(state212[59])<<24
		if exp != 0 && exp != 0xffffffff && now.Unix() >= int64(exp) {
			return fmt.Errorf("forging item instance expired")
		}
	}
	if cells := section(script.Cells, "[expiration date]"); len(cells) != 0 {
		if len(cells) != 1 || cells[0].Type != 6 {
			return fmt.Errorf("invalid forging expiration")
		}
		cst := time.FixedZone("CST", 8*3600)
		exp, err := time.ParseInLocation("2006-01-02 15:04:05", strings.TrimSpace(cells[0].Text), cst)
		if err != nil {
			return fmt.Errorf("invalid forging expiration")
		}
		if now.After(exp) {
			return fmt.Errorf("forging item expired")
		}
	}
	if cells := section(script.Cells, "[usable job]"); len(cells) != 0 {
		allowedAll, allowedJob := false, false
		for _, t := range cells {
			if t.Type != 6 {
				return fmt.Errorf("invalid usable job list")
			}
			if t.Text == "[all]" {
				allowedAll = true
			}
			if t.Text == job {
				allowedJob = true
			}
		}
		if !allowedAll && !allowedJob {
			return fmt.Errorf("forging item job restriction")
		}
	}
	places := section(script.Cells, "[action usable place]")
	if len(places) == 0 {
		if !ticket {
			return fmt.Errorf("Portable forging requires town")
		}
	} else {
		ok := false
		for _, t := range places {
			if t.Type == 6 && (t.Text == "[village]" || t.Text == "[seria room]") {
				ok = true
			}
		}
		if !ok {
			return fmt.Errorf("forging item cannot be used in town")
		}
	}
	for _, tag := range []string{"[package data]", "[hp recovery]", "[mp recovery]", "[sanity recovery]"} {
		if len(section(script.Cells, tag)) != 0 {
			return fmt.Errorf("forging item has unsupported consumable data %s", tag)
		}
	}
	confirmPath := section(script.Cells, "[open confirm ui path]")
	confirmMessage := section(script.Cells, "[open confirm input message]")
	if len(confirmPath) != 0 || len(confirmMessage) != 0 {
		if !ticket || len(confirmPath) != 1 || confirmPath[0].Type != 6 || confirmPath[0].Text != "UI/BoosterConfirmPopup/JobTypeGenuine.xui" ||
			len(confirmMessage) != 1 || confirmMessage[0].Type != 6 || strings.TrimSpace(confirmMessage[0].Text) == "" {
			return fmt.Errorf("forging item has unsupported confirmation metadata")
		}
	}
	for i, t := range script.Cells {
		if t.Type != 3 || strings.HasPrefix(t.Text, "[/") {
			continue
		}
		name := t.Text
		if name == "" || name == "[" || name == "]" {
			continue
		}
		if name == "[equipment reinforcement ticket]" || name == "[equipment amplify reinforcement ticket]" {
			return fmt.Errorf("forging item has non-forging ticket section %s at cell %d", name, i)
		}
		if upgradeAllowedSections[name] || name == forgeFixedTicketTag || name == "[possible job and grow type]" {
			continue
		}
		return fmt.Errorf("forging item has unhandled section %s at cell %d", name, i)
	}
	return nil
}

// CheckFixedTicketTarget checks the fixed forging ticket target level range
// and [unused rarity].
func CheckFixedTicketTarget(script Script, rule ForgeFixedRule, target ForgeEquipmentRule) error {
	if target.MinimumLevel < rule.MinEquipment || target.MinimumLevel > rule.MaxEquipment {
		return fmt.Errorf("Portable forging equipment-level restriction")
	}
	for _, t := range section(script.Cells, "[unused rarity]") {
		excluded, err := amplTokenInt(t)
		if err != nil || int(excluded) == target.Rarity {
			return fmt.Errorf("Invalid or excluded forging rarity")
		}
	}
	return nil
}

// CheckPortableTarget checks the portable forging target item-level range,
// [reinforcement usable item list] and [possible job and grow type].
func CheckPortableTarget(script Script, rule ForgePortableRule, target ForgeEquipmentRule, job string, growth int) error {
	if target.MinimumLevel < rule.MinEquipment || target.MinimumLevel > rule.MaxEquipment {
		return fmt.Errorf("Portable forging equipment-level restriction")
	}
	if cells := section(script.Cells, "[reinforcement usable item list]"); len(cells) != 0 {
		found := false
		for _, t := range cells {
			if n, err := amplTokenInt(t); err == nil && uint32(n) == target.Template {
				found = true
			}
		}
		if !found {
			return fmt.Errorf("Portable forging equipment restriction")
		}
	}
	if cells := section(script.Cells, "[possible job and grow type]"); len(cells) != 0 {
		if len(cells)%2 != 0 {
			return fmt.Errorf("Portable forging profession restriction")
		}
		found := false
		for i := 0; i < len(cells); i += 2 {
			if cells[i].Type == 6 && cells[i].Text == job {
				if n, err := amplTokenInt(cells[i+1]); err == nil && int(n) == growth {
					found = true
				}
			}
		}
		if !found {
			return fmt.Errorf("Portable forging profession restriction")
		}
	}
	return nil
}
