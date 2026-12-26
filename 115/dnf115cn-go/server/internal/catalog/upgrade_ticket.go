package catalog

import (
	"errors"
	"fmt"
	"math"
	"strings"
	"sync"
	"time"

	"dnflocal/internal/pvf"
)

// UpgradeMode is the op80 ticket mode: 0 = reinforcement, 1 = amplification.
type UpgradeMode byte

const (
	UpgradeModeReinforce UpgradeMode = 0
	UpgradeModeAmplify   UpgradeMode = 1
)

// ErrUpgradeUnsupported marks paths reserved for module02 stages 2B/2C (paid,
// shared-material, safe, destruction compensation, new portable/protection
// variants, cooldowns). Handlers reject these without consuming anything and
// log upgrade_80_unsupported.
var ErrUpgradeUnsupported = errors.New("upgrade ticket feature not implemented in 2A")

// UpgradeTicketRule is the parsed PvfUpgradeTicket rule (fixed tickets use
// Level/Percent; portable tickets use Level=current+1 and Percent=0).
type UpgradeTicketRule struct {
	Mode         UpgradeMode `json:"mode"`
	Level        byte        `json:"level"`
	Percent      int         `json:"percent"`
	MinEquipment int         `json:"min_equipment"`
	MaxEquipment int         `json:"max_equipment"`
}

type UpgradeStep struct {
	FailureWeight int  `json:"failure_weight"`
	Penalty       byte `json:"penalty"`
	Decrease      byte `json:"decrease"`
}

type UpgradeReinforceStep struct {
	Weapon UpgradeStep `json:"weapon"`
	Other  UpgradeStep `json:"other"`
}

type ProtectionRule struct {
	Mode  UpgradeMode `json:"mode"`
	Floor byte        `json:"floor"`
	Super bool        `json:"super"`
}

type EquipmentRule struct {
	Template     uint32 `json:"template"`
	Type         string `json:"type"`
	MinimumLevel int    `json:"minimum_level"`
	Rarity       int    `json:"rarity"`
}

type UpgradeTicketCatalog struct {
	Source       pvf.ArchiveSnapshot    `json:"source"`
	RowsNormal   int                    `json:"rows_normal"`
	RowsAmplify  int                    `json:"rows_amplify"`
	NormalSteps  []UpgradeReinforceStep `json:"-"`
	AmplifySteps []UpgradeStep          `json:"-"`
	paidNormal   uint32
	paidAmplify  uint32

	paidNormalTable  *PaidUpgradeTable
	paidAmplifyTable *PaidUpgradeTable

	archive        *pvf.Archive
	stackablePaths map[uint32]string
	equipmentPaths map[uint32]string
	mu             sync.Mutex
	stackCache     map[uint32]Script
	equipCache     map[uint32]Script
}

var upgradeEquipmentTypes = map[string]bool{
	"[weapon]": true, "[coat]": true, "[pants]": true, "[shoulder]": true,
	"[waist]": true, "[shoes]": true, "[amulet]": true, "[wrist]": true,
	"[ring]": true, "[support]": true, "[magic stone]": true, "[earring]": true,
}

// upgradeAllowedSections is the C# SupportedSections + PvfConsumableRules
// descriptive tags + portable metadata accepted by PvfPortableAmplification.
// [usable period] is accepted as local permanent-item metadata (never expires).
var upgradeAllowedSections = map[string]bool{
	// C# SupportedSections
	"[equipment reinforcement ticket]": true, "[equipment amplify reinforcement ticket]": true,
	"[check usable itemlevel]": true, "[reinforcement usable item list]": true,
	"[possible equipment part]": true, "[unused rarity]": true, "[action usable place]": true, "[action type]": true,
	"[trade limit]": true, "[trade only auction]": true, "[fatiguetime monthly delete]": true,
	"[icon marks]": true, "[need material]": true, "[impossible contents]": true,
	"[item category]": true, "[purchase limit]": true, "[hide booster info]": true,
	"[name2]": true, "[open confirm ui path]": true, "[open confirm input message]": true,
	"[explain alpha]": true, "[mileage item version]": true,
	// PvfConsumableRules descriptive/stackable sections
	"[name]": true, "[explain]": true, "[flavor text]": true, "[grade]": true,
	"[rarity]": true, "[usable job]": true, "[attach type]": true, "[minimum level]": true,
	"[weight]": true, "[icon]": true, "[field image]": true, "[stackable type]": true,
	"[move wav]": true, "[cool time]": true, "[cooltime group]": true, "[stack limit]": true,
	"[expiration date]": true, "[hp recovery]": true, "[mp recovery]": true,
	"[package data]": true, "[additional effect ani]": true, "[cerashop detail info template]": true,
	"[show special package open popup]": true, "[creation rate]": true, "[price]": true,
	"[value]": true, "[active status recovery]": true, "[sanity recovery]": true,
	"[action usable dungeon]": true, "[item group name]": true, "[inventory quick slot group]": true,
	// local portable metadata accepted by 2A
	"[usable period]": true, "[seria welcome]": true, "[action usable server type]": true,
	"[weekly delete item]": true, "[able expire by em]": true,
	// 2B safe-upgrade material descriptive sections (CN 1.0.3 sources).
	"[detail explain for stackable]": true, "[alternative materials]": true,
}

func ImportUpgradeTicketCatalog(a *pvf.Archive) (*UpgradeTicketCatalog, error) {
	if a == nil {
		return nil, fmt.Errorf("upgrade ticket: nil PVF archive")
	}
	out := &UpgradeTicketCatalog{
		Source:         a.Snapshot(),
		archive:        a,
		stackablePaths: map[uint32]string{},
		equipmentPaths: map[uint32]string{},
		stackCache:     map[uint32]Script{},
		equipCache:     map[uint32]Script{},
	}
	normalRows, err := readUpgradeTable(a, "etc/upgrade.etc", "normal")
	if err != nil {
		return nil, err
	}
	ampRows, err := readUpgradeTable(a, "etc/amplifyupgrade.etc", "amplify")
	if err != nil {
		return nil, err
	}
	out.NormalSteps = make([]UpgradeReinforceStep, len(normalRows))
	out.paidNormal = uint32(normalRows[0][14])
	for i, row := range normalRows {
		if row[14] <= 0 || row[15] <= 0 {
			return nil, fmt.Errorf("upgrade ticket: normal row %d invalid material/cost", i)
		}
		weapon, err := upgradeStep(row[8], row[10], row[11])
		if err != nil {
			return nil, fmt.Errorf("upgrade ticket: normal row %d weapon: %w", i, err)
		}
		other, err := upgradeStep(row[9], row[12], row[13])
		if err != nil {
			return nil, fmt.Errorf("upgrade ticket: normal row %d other: %w", i, err)
		}
		out.NormalSteps[i] = UpgradeReinforceStep{Weapon: weapon, Other: other}
	}
	out.AmplifySteps = make([]UpgradeStep, len(ampRows))
	out.paidAmplify = uint32(ampRows[0][14])
	for i, row := range ampRows {
		if row[14] <= 0 || row[15] != int64(i+1) {
			return nil, fmt.Errorf("upgrade ticket: amplify row %d invalid material/level control", i)
		}
		step, err := upgradeStep(row[8], row[10], row[11])
		if err != nil {
			return nil, fmt.Errorf("upgrade ticket: amplify row %d: %w", i, err)
		}
		out.AmplifySteps[i] = step
	}
	out.RowsNormal = len(out.NormalSteps)
	out.RowsAmplify = len(out.AmplifySteps)
	out.paidNormalTable, err = readPaidUpgradeTable(a, "etc/upgrade.etc", "normal", UpgradeModeReinforce)
	if err != nil {
		return nil, err
	}
	out.paidAmplifyTable, err = readPaidUpgradeTable(a, "etc/amplifyupgrade.etc", "amplify", UpgradeModeAmplify)
	if err != nil {
		return nil, err
	}

	stackRaw, err := a.Tokens("list/stackable.lst")
	if err != nil {
		return nil, fmt.Errorf("upgrade ticket: read list/stackable.lst: %w", err)
	}
	out.stackablePaths, err = IndexedPaths(stackRaw)
	if err != nil {
		return nil, fmt.Errorf("upgrade ticket: index list/stackable.lst: %w", err)
	}
	equipRaw, err := a.Tokens("list/equipment.lst")
	if err != nil {
		return nil, fmt.Errorf("upgrade ticket: read list/equipment.lst: %w", err)
	}
	out.equipmentPaths, err = IndexedPaths(equipRaw)
	if err != nil {
		return nil, fmt.Errorf("upgrade ticket: index list/equipment.lst: %w", err)
	}
	return out, nil
}

func readUpgradeTable(a *pvf.Archive, path, want string) ([][]int64, error) {
	cells, err := a.Tokens(path)
	if err != nil {
		return nil, fmt.Errorf("upgrade ticket: read %s: %w", path, err)
	}
	start := -1
	for i, t := range cells {
		if t.Type == 3 && strings.EqualFold(t.Text, "[table type]") && i+1 < len(cells) && cells[i+1].Type == 6 && cells[i+1].Text == want {
			start = i
			break
		}
	}
	if start < 0 {
		return nil, fmt.Errorf("upgrade ticket: %s has no [table type] %s", path, want)
	}
	end := -1
	for i := start + 2; i < len(cells); i++ {
		if cells[i].Type == 3 && strings.EqualFold(cells[i].Text, "[/table]") {
			end = i
			break
		}
	}
	if end < 0 || end <= start+2 || (end-start-2)%24 != 0 {
		return nil, fmt.Errorf("upgrade ticket: unsupported %s table shape", want)
	}
	body := cells[start+2 : end]
	rows := make([][]int64, 0, len(body)/24)
	for r := 0; r < len(body)/24; r++ {
		row := make([]int64, 24)
		for c := 0; c < 24; c++ {
			t := body[r*24+c]
			if t.Type != 0 && t.Type != 2 {
				return nil, fmt.Errorf("upgrade ticket: %s row %d cell %d is not numeric", want, r, c)
			}
			// Weight-only float columns (0,5,7,16..23 in the source tables)
			// are intentionally ignored; the integer columns used by the
			// ticket path (failure weights, penalties, decreases, material,
			// cost) must be integral.
			switch c {
			case 8, 9, 10, 11, 12, 13, 14, 15:
				n, e := amplTokenInt(t)
				if e != nil {
					return nil, fmt.Errorf("upgrade ticket: %s row %d cell %d: %w", want, r, c, e)
				}
				row[c] = n
			}
		}
		rows = append(rows, row)
	}
	if len(rows) == 0 {
		return nil, fmt.Errorf("upgrade ticket: %s table empty", want)
	}
	return rows, nil
}

func upgradeStep(weight, penalty, decrease int64) (UpgradeStep, error) {
	if weight < 0 || weight > 100000 {
		return UpgradeStep{}, fmt.Errorf("failure weight %d out of range", weight)
	}
	if penalty < 1 || penalty > 3 {
		return UpgradeStep{}, fmt.Errorf("penalty %d out of range", penalty)
	}
	if decrease < 0 || decrease > 255 {
		return UpgradeStep{}, fmt.Errorf("decrease %d out of range", decrease)
	}
	return UpgradeStep{FailureWeight: int(weight), Penalty: byte(penalty), Decrease: byte(decrease)}, nil
}

// StackableScript resolves and decodes a stackable item script. Results are
// cached by item id; the archive itself is read-only.
func (c *UpgradeTicketCatalog) StackableScript(item uint32) (Script, error) {
	if c == nil || c.archive == nil {
		return Script{}, fmt.Errorf("upgrade ticket: catalog unavailable")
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

func (c *UpgradeTicketCatalog) EquipmentScript(item uint32) (Script, error) {
	if c == nil || c.archive == nil {
		return Script{}, fmt.Errorf("upgrade ticket: catalog unavailable")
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

func (c *UpgradeTicketCatalog) HasStackable(item uint32) bool {
	if c == nil {
		return false
	}
	_, ok := c.stackablePaths[item]
	return ok
}

// StackableDef decodes the generic stackable-item definition used by bag
// placement/move checks. It resolves the template through list/stackable.lst
// and reads [stackable type], [stack limit] and [minimum level] from the PVF
// script, so no item-id allowlist is required.
func (c *UpgradeTicketCatalog) StackableDef(item uint32) (Item, bool) {
	script, err := c.StackableScript(item)
	if err != nil {
		return Item{}, false
	}
	types := section(script.Cells, "[stackable type]")
	if len(types) == 0 || types[0].Type != 6 || types[0].Text == "" {
		return Item{}, false
	}
	def := Item{ID: item, Source: script, Kind: types[0].Text, Stackable: true}
	if lim := section(script.Cells, "[stack limit]"); len(lim) == 1 && lim[0].Type == 0 && lim[0].Value > 0 {
		def.StackLimit = uint32(lim[0].Value)
	}
	if lv := section(script.Cells, "[minimum level]"); len(lv) == 1 && lv[0].Type == 0 && lv[0].Value >= 0 && lv[0].Value <= math.MaxInt32 {
		def.MinimumLevel = int32(lv[0].Value)
	}
	return def, true
}

// PaidMaterial returns the paid-upgrade material item id from row 0 of the
// matching table (3037 normal / 3242 amplify in 56.5). 2A only uses it to
// recognise and reject paid-material requests as unsupported 2B.
func (c *UpgradeTicketCatalog) PaidMaterial(mode UpgradeMode) uint32 {
	if c == nil {
		return 0
	}
	if mode == UpgradeModeAmplify {
		return c.paidAmplify
	}
	return c.paidNormal
}

// ParseFixedRule parses a fixed [equipment reinforcement ticket] or
// [equipment amplify reinforcement ticket] script.
func (c *UpgradeTicketCatalog) ParseFixedRule(script Script) (UpgradeTicketRule, error) {
	reinforce, ok1, err := upgradeSection(script.Cells, "[equipment reinforcement ticket]")
	if err != nil {
		return UpgradeTicketRule{}, err
	}
	amplify, ok2, err := upgradeSection(script.Cells, "[equipment amplify reinforcement ticket]")
	if err != nil {
		return UpgradeTicketRule{}, err
	}
	if (ok1 && len(reinforce) > 0) == (ok2 && len(amplify) > 0) {
		return UpgradeTicketRule{}, fmt.Errorf("not a unique upgrade ticket")
	}
	cells := reinforce
	mode := UpgradeModeReinforce
	if ok2 && len(amplify) > 0 {
		cells = amplify
		mode = UpgradeModeAmplify
	}
	if len(cells) != 4 {
		return UpgradeTicketRule{}, fmt.Errorf("unsupported upgrade ticket rule")
	}
	level64, err := amplTokenInt(cells[0])
	if err != nil || level64 <= 0 || level64 > 31 {
		return UpgradeTicketRule{}, fmt.Errorf("unsupported upgrade ticket level")
	}
	percent64, err := amplTokenInt(cells[1])
	if err != nil || percent64 < 0 || percent64 > 100 {
		return UpgradeTicketRule{}, fmt.Errorf("unsupported upgrade ticket percent")
	}
	word, err := amplTokenText(cells[2])
	if err != nil || word != "fixed" {
		return UpgradeTicketRule{}, fmt.Errorf("unsupported upgrade ticket rule")
	}
	extra, err := amplTokenInt(cells[3])
	if err != nil || extra != -1 {
		return UpgradeTicketRule{}, fmt.Errorf("unsupported upgrade ticket rule")
	}
	minLv, maxLv, err := portableItemRange(script)
	if err != nil {
		return UpgradeTicketRule{}, err
	}
	return UpgradeTicketRule{Mode: mode, Level: byte(level64), Percent: int(percent64), MinEquipment: minLv, MaxEquipment: maxLv}, nil
}

// PortableAction returns the first [action type] text if it names one of the
// portable upgrade/amplify actions (including new variants, which 2A rejects).
func PortableAction(script Script) (string, bool) {
	cells := section(script.Cells, "[action type]")
	if len(cells) == 0 || cells[0].Type != 6 {
		return "", false
	}
	switch cells[0].Text {
	case "[portable upgrade]", "[new portable upgrade]", "[portable amplify]", "[new portable amplify]":
		return cells[0].Text, true
	}
	return "", false
}

func portableItemRange(script Script) (int, int, error) {
	cells := section(script.Cells, "[check usable itemlevel]")
	if len(cells) == 0 {
		return 0, math.MaxInt32, nil
	}
	if len(cells) != 2 {
		return 0, 0, fmt.Errorf("invalid portable ticket equipment range")
	}
	a, err := amplTokenInt(cells[0])
	if err != nil || a < 0 || a > math.MaxInt32 {
		return 0, 0, fmt.Errorf("invalid portable ticket equipment range")
	}
	b, err := amplTokenInt(cells[1])
	if err != nil || b < a || b > math.MaxInt32 {
		return 0, 0, fmt.Errorf("invalid portable ticket equipment range")
	}
	return int(a), int(b), nil
}

func (c *UpgradeTicketCatalog) RequirePortableAmplify(script Script, level byte, protected bool) (UpgradeStep, UpgradeTicketRule, error) {
	cells := section(script.Cells, "[action type]")
	if len(cells) == 0 || cells[0].Type != 6 {
		return UpgradeStep{}, UpgradeTicketRule{}, fmt.Errorf("not a portable amplifier")
	}
	tag := cells[0].Text
	if tag == "[new portable amplify]" {
		return UpgradeStep{}, UpgradeTicketRule{}, fmt.Errorf("%w: new portable amplify", ErrUpgradeUnsupported)
	}
	if tag != "[portable amplify]" || len(cells) != 3 {
		return UpgradeStep{}, UpgradeTicketRule{}, fmt.Errorf("unsupported portable amplifier")
	}
	low, err := amplTokenInt(cells[1])
	if err != nil {
		return UpgradeStep{}, UpgradeTicketRule{}, fmt.Errorf("unsupported portable amplifier")
	}
	high, err := amplTokenInt(cells[2])
	if err != nil || low < 0 || high < low || int64(level) < low || int64(level) > high || level >= 31 || int(level) >= len(c.AmplifySteps) {
		return UpgradeStep{}, UpgradeTicketRule{}, fmt.Errorf("portable amplifier level restriction")
	}
	step := c.AmplifySteps[int(level)]
	if step.Penalty == 3 && !protected {
		return UpgradeStep{}, UpgradeTicketRule{}, fmt.Errorf("%w: destructive amplification compensation", ErrUpgradeUnsupported)
	}
	minLv, maxLv, err := portableItemRange(script)
	if err != nil {
		return UpgradeStep{}, UpgradeTicketRule{}, err
	}
	rule := UpgradeTicketRule{Mode: UpgradeModeAmplify, Level: level + 1, Percent: 0, MinEquipment: minLv, MaxEquipment: maxLv}
	return step, rule, nil
}

func (c *UpgradeTicketCatalog) RequirePortableReinforce(script Script, level byte, weapon, protected bool) (UpgradeStep, UpgradeTicketRule, error) {
	cells := section(script.Cells, "[action type]")
	if len(cells) == 0 || cells[0].Type != 6 {
		return UpgradeStep{}, UpgradeTicketRule{}, fmt.Errorf("not a portable reinforcer")
	}
	tag := cells[0].Text
	if tag == "[new portable upgrade]" {
		return UpgradeStep{}, UpgradeTicketRule{}, fmt.Errorf("%w: new portable upgrade", ErrUpgradeUnsupported)
	}
	if tag != "[portable upgrade]" || len(cells) != 3 {
		return UpgradeStep{}, UpgradeTicketRule{}, fmt.Errorf("unsupported portable reinforcer")
	}
	low, err := amplTokenInt(cells[1])
	if err != nil {
		return UpgradeStep{}, UpgradeTicketRule{}, fmt.Errorf("unsupported portable reinforcer")
	}
	high, err := amplTokenInt(cells[2])
	if err != nil || low < 0 || high < low || int64(level) < low || int64(level) > high || level >= 31 || int(level) >= len(c.NormalSteps) {
		return UpgradeStep{}, UpgradeTicketRule{}, fmt.Errorf("portable reinforcer level restriction")
	}
	step := c.NormalSteps[int(level)].Other
	if weapon {
		step = c.NormalSteps[int(level)].Weapon
	}
	if step.Penalty == 3 && !protected {
		return UpgradeStep{}, UpgradeTicketRule{}, fmt.Errorf("%w: destructive reinforcement compensation", ErrUpgradeUnsupported)
	}
	minLv, maxLv, err := portableItemRange(script)
	if err != nil {
		return UpgradeStep{}, UpgradeTicketRule{}, err
	}
	rule := UpgradeTicketRule{Mode: UpgradeModeReinforce, Level: level + 1, Percent: 0, MinEquipment: minLv, MaxEquipment: maxLv}
	return step, rule, nil
}

// ReadProtection returns the protection rule when script is a protection
// ticket for mode and current level is above its floor. Old-style 1-cell
// actions have Floor=0/Super=false; new-style actions are 2C-unsupported.
func (c *UpgradeTicketCatalog) ReadProtection(script Script, mode UpgradeMode, level byte) (ProtectionRule, bool, error) {
	cells := section(script.Cells, "[action type]")
	if len(cells) == 0 || cells[0].Type != 6 {
		return ProtectionRule{}, false, nil
	}
	oldTag := "[protect equipment]"
	newTag := "[new protect equipment]"
	if mode == UpgradeModeAmplify {
		oldTag = "[amplify protect equipment]"
		newTag = "[new amplify protect equipment]"
	}
	if cells[0].Text == newTag {
		if len(cells) != 2 {
			return ProtectionRule{}, false, nil
		}
		return ProtectionRule{}, false, fmt.Errorf("%w: %s", ErrUpgradeUnsupported, newTag)
	}
	if cells[0].Text != oldTag || len(cells) != 1 {
		return ProtectionRule{}, false, nil
	}
	if level <= 0 {
		return ProtectionRule{}, false, nil
	}
	return ProtectionRule{Mode: mode, Floor: 0, Super: false}, true, nil
}

// CooldownMilliseconds returns the last numeric [cool time] value (0 when absent).
func CooldownMilliseconds(script Script) int {
	cells := section(script.Cells, "[cool time]")
	for i := len(cells) - 1; i >= 0; i-- {
		if cells[i].Type == 0 || cells[i].Type == 2 {
			if n, err := amplTokenInt(cells[i]); err == nil && n > 0 {
				return int(n)
			}
		}
	}
	return 0
}

// CheckStackableEligibility applies PvfConsumableRules / PvfUpgradeTicket
// eligibility checks: quantity, minimum level, expiry, job, usable place and
// unsupported-section whitelist. state212 is the virtual stack state; its
// [56:60] is treated as expiry (0/0xffffffff = none).
func (c *UpgradeTicketCatalog) CheckStackableEligibility(script Script, charLevel int, job string, quantity uint32, state212 []byte, now time.Time) error {
	if quantity == 0 {
		return fmt.Errorf("ticket quantity is zero")
	}
	if stackType := section(script.Cells, "[stackable type]"); len(stackType) < 2 || stackType[0].Type != 6 {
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
		return fmt.Errorf("character level %d below ticket minimum %d", charLevel, minLv)
	}
	if len(state212) == 212 {
		exp := uint32(state212[56]) | uint32(state212[57])<<8 | uint32(state212[58])<<16 | uint32(state212[59])<<24
		if exp != 0 && exp != 0xffffffff && now.Unix() >= int64(exp) {
			return fmt.Errorf("ticket instance expired")
		}
	}
	if cells := section(script.Cells, "[expiration date]"); len(cells) != 0 {
		if len(cells) != 1 || cells[0].Type != 6 {
			return fmt.Errorf("invalid ticket expiration")
		}
		cst := time.FixedZone("CST", 8*3600)
		exp, err := time.ParseInLocation("2006-01-02 15:04:05", strings.TrimSpace(cells[0].Text), cst)
		if err != nil {
			return fmt.Errorf("invalid ticket expiration")
		}
		if now.After(exp) {
			return fmt.Errorf("ticket expired")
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
			return fmt.Errorf("ticket job restriction")
		}
	}
	if cells := section(script.Cells, "[action usable place]"); len(cells) != 0 {
		ok := false
		for _, t := range cells {
			if t.Type == 6 && (t.Text == "[village]" || t.Text == "[seria room]") {
				ok = true
			}
		}
		if !ok {
			return fmt.Errorf("ticket cannot be used in town")
		}
	}
	for i, t := range script.Cells {
		if t.Type != 3 || strings.HasPrefix(t.Text, "[/") {
			continue
		}
		// Ignore bracket tokens without a name.
		name := t.Text
		if name == "" || name == "[" || name == "]" {
			continue
		}
		if !upgradeAllowedSections[name] {
			// Only opening section tags at token boundaries matter; text data
			// tokens use type 6 in this PVF format.
			return fmt.Errorf("ticket has unhandled section %s at cell %d", name, i)
		}
	}
	return nil
}

// EquipmentRule reads the equipment guard fields used by ticket targeting.
func (c *UpgradeTicketCatalog) EquipmentRule(template uint32) (EquipmentRule, error) {
	script, err := c.EquipmentScript(template)
	if err != nil {
		return EquipmentRule{}, fmt.Errorf("target is not equipment: %w", err)
	}
	typeCells := section(script.Cells, "[equipment type]")
	if len(typeCells) < 1 || typeCells[0].Type != 6 {
		return EquipmentRule{}, fmt.Errorf("target equipment type missing")
	}
	minCells := section(script.Cells, "[minimum level]")
	if len(minCells) != 1 {
		return EquipmentRule{}, fmt.Errorf("target equipment minimum level missing")
	}
	minLv, err := amplTokenInt(minCells[0])
	if err != nil || minLv < 0 || minLv > math.MaxInt32 {
		return EquipmentRule{}, fmt.Errorf("target equipment minimum level invalid")
	}
	rarCells := section(script.Cells, "[rarity]")
	if len(rarCells) != 1 {
		return EquipmentRule{}, fmt.Errorf("target equipment rarity missing")
	}
	rar, err := amplTokenInt(rarCells[0])
	if err != nil || rar < 0 || rar > math.MaxInt32 {
		return EquipmentRule{}, fmt.Errorf("target equipment rarity invalid")
	}
	return EquipmentRule{Template: template, Type: typeCells[0].Text, MinimumLevel: int(minLv), Rarity: int(rar)}, nil
}

// RequireTicketTarget implements PvfUpgradeTicket.RequireTarget.
func (c *UpgradeTicketCatalog) RequireTicketTarget(ticket Script, rule UpgradeTicketRule, target EquipmentRule) error {
	if !upgradeEquipmentTypes[target.Type] || target.MinimumLevel < rule.MinEquipment || target.MinimumLevel > rule.MaxEquipment {
		return fmt.Errorf("ticket equipment type or level restriction")
	}
	if cells := section(ticket.Cells, "[reinforcement usable item list]"); len(cells) != 0 {
		found := false
		for _, t := range cells {
			if n, err := amplTokenInt(t); err == nil && uint32(n) == target.Template {
				found = true
			}
		}
		if !found {
			return fmt.Errorf("ticket requires specific equipment")
		}
	}
	if cells := section(ticket.Cells, "[possible equipment part]"); len(cells) != 0 {
		found := false
		for _, t := range cells {
			if t.Type == 6 && t.Text == target.Type {
				found = true
			}
		}
		if !found {
			return fmt.Errorf("ticket equipment part restriction")
		}
	}
	if cells := section(ticket.Cells, "[unused rarity]"); len(cells) != 0 {
		for _, t := range cells {
			if n, err := amplTokenInt(t); err == nil && int(n) == target.Rarity {
				return fmt.Errorf("ticket excludes this rarity")
			}
		}
	}
	for _, tag := range []string{"[impossible upgrade]", "[impossible reinforce]", "[impossible amplification]"} {
		if hasSection(ticket.Cells, tag) && (rule.Mode == UpgradeModeAmplify || tag != "[impossible amplification]") {
			return fmt.Errorf("equipment forbids this upgrade")
		}
	}
	return nil
}

// RequirePortableTargetExtra applies the portable-only target checks.
func RequirePortableTargetExtra(script Script, target EquipmentRule, amplify bool) error {
	if amplify {
		if target.Rarity < 2 {
			return fmt.Errorf("equipment does not allow portable amplification")
		}
		for _, t := range section(script.Cells, "[impossible contents]") {
			if t.Type == 6 && t.Text == "amplify upgrade" {
				return fmt.Errorf("equipment does not allow portable amplification")
			}
		}
		return nil
	}
	for _, t := range section(script.Cells, "[impossible contents]") {
		if t.Type == 6 && (t.Text == "upgrade" || t.Text == "reinforce") {
			return fmt.Errorf("equipment does not allow portable reinforcement")
		}
	}
	return nil
}

func hasSection(cells []pvf.Token, tag string) bool {
	for _, t := range cells {
		if t.Type == 3 && strings.EqualFold(t.Text, tag) {
			return true
		}
	}
	return false
}

func upgradeSection(cells []pvf.Token, tag string) ([]pvf.Token, bool, error) {
	count := 0
	for _, t := range cells {
		if t.Type == 3 && strings.EqualFold(t.Text, tag) {
			count++
		}
	}
	if count > 1 {
		return nil, false, fmt.Errorf("ambiguous ticket field %s", tag)
	}
	if count == 0 {
		return nil, false, nil
	}
	for i, t := range cells {
		if t.Type == 3 && strings.EqualFold(t.Text, tag) {
			j := i + 1
			for j < len(cells) && cells[j].Type != 3 {
				j++
			}
			return cells[i+1 : j], true, nil
		}
	}
	return nil, false, nil
}

// TicketFamilies reports how many op80 ticket rule families 2A understands:
// fixed reinforce, fixed amplify, portable reinforce, portable amplify.
func (c *UpgradeTicketCatalog) TicketFamilies() int {
	return 4
}
