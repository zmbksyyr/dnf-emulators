package catalog

import (
	"fmt"
	"strconv"
	"strings"

	"dnflocal/internal/pvf"
)

const (
	// Stage7 op2135 equipment upgrade tables (read-only PVF text scripts).
	EquipmentUpgradePath      = "etc/newrandomoption/equipmentupgrade.cos"
	EquipmentUpgradeLimitPath = "etc/sacrosanctupgradelimitcount.cos"
	EquipmentUpgradeLevelPath = "etc/newrandomoption/randomoptionleveldesign.etc"
)

type EquipmentUpgradeCost struct {
	Item  uint32 `json:"item"`
	Count uint32 `json:"count"`
}

type EquipmentUpgradeGroup struct {
	Mode                uint32
	Upgrades            map[uint32]uint32
	RequiredExperience  uint64
	RequiredOptionLevel int32
	Costs               []EquipmentUpgradeCost
}

type OptionLevelThreshold struct {
	Level      int32
	Experience uint64
}

type EquipmentUpgradeEquipment struct {
	Rule                 EquipmentRule
	Jobs                 []string
	IsNotNewRandomOption bool
}

// EquipmentUpgradeCatalog is the parsed form of the two stage7 PVF text
// tables plus the random-option level curve. Base provides list/equipment.lst
// and list/stackable.lst lookups already loaded by the server.
type EquipmentUpgradeCatalog struct {
	Groups       map[uint32]EquipmentUpgradeGroup
	AccountLimit int32
	Limited      map[uint32]struct{}
	Base         *UpgradeTicketCatalog
	optionLevels map[int32][]OptionLevelThreshold
}

// ImportEquipmentUpgradeCatalog reads and validates the op2135 catalog from an
// already-open PVF archive. The two .cos files are text scripts (data type 3);
// randomoptionleveldesign.etc is a normal binary token script.
func ImportEquipmentUpgradeCatalog(a *pvf.Archive, base *UpgradeTicketCatalog) (*EquipmentUpgradeCatalog, error) {
	if a == nil || base == nil {
		return nil, fmt.Errorf("equipment upgrade catalog requires PVF archive and base catalog")
	}
	upgradeText, err := a.ReadText(EquipmentUpgradePath)
	if err != nil {
		return nil, fmt.Errorf("read %s: %w", EquipmentUpgradePath, err)
	}
	limitText, err := a.ReadText(EquipmentUpgradeLimitPath)
	if err != nil {
		return nil, fmt.Errorf("read %s: %w", EquipmentUpgradeLimitPath, err)
	}
	levelScript, err := ReadScript(a, EquipmentUpgradeLevelPath)
	if err != nil {
		return nil, fmt.Errorf("read %s: %w", EquipmentUpgradeLevelPath, err)
	}
	return parseEquipmentUpgradeCatalog(upgradeText, limitText, levelScript.Cells, base)
}

func parseEquipmentUpgradeCatalog(upgradeText, limitText string, levelCells []pvf.Token, base *UpgradeTicketCatalog) (*EquipmentUpgradeCatalog, error) {
	if base == nil {
		return nil, fmt.Errorf("equipment upgrade catalog requires base catalog")
	}
	upgradeTokens, err := tokenizeTextScript(upgradeText)
	if err != nil {
		return nil, fmt.Errorf("tokenize %s: %w", EquipmentUpgradePath, err)
	}
	limitTokens, err := tokenizeTextScript(limitText)
	if err != nil {
		return nil, fmt.Errorf("tokenize %s: %w", EquipmentUpgradeLimitPath, err)
	}
	cat := &EquipmentUpgradeCatalog{
		Groups: make(map[uint32]EquipmentUpgradeGroup),
		Base:   base,
	}
	for _, spec := range []struct {
		mode  uint32
		label string
	}{
		{1, "equipment upgrade group"},
		{2, "sacrosanct upgrade group"},
	} {
		groupBlocks, e := textBlocks(upgradeTokens, spec.label)
		if e != nil {
			return nil, e
		}
		if len(groupBlocks) != 1 {
			return nil, fmt.Errorf("%s block count = %d, want 1", spec.label, len(groupBlocks))
		}
		group, e := parseEquipmentUpgradeGroup(spec.mode, groupBlocks[0])
		if e != nil {
			return nil, fmt.Errorf("%s: %w", spec.label, e)
		}
		cat.Groups[spec.mode] = group
	}

	accountLimit, ok, e := textOptionalInt(limitTokens, "account limit count")
	if e != nil {
		return nil, e
	}
	if !ok || accountLimit <= 0 {
		return nil, fmt.Errorf("invalid sacrosanct upgrade limit: account limit count=%d", accountLimit)
	}
	cat.AccountLimit = accountLimit
	limitList, e := textSingleBlock(limitTokens, "limit item list")
	if e != nil {
		return nil, e
	}
	items, e := textBlockInts(limitList)
	if e != nil {
		return nil, e
	}
	if len(items) == 0 {
		return nil, fmt.Errorf("invalid sacrosanct upgrade limit: empty limit item list")
	}
	cat.Limited = make(map[uint32]struct{}, len(items))
	for _, v := range items {
		if v <= 0 {
			return nil, fmt.Errorf("invalid sacrosanct upgrade limit item %d", v)
		}
		cat.Limited[uint32(v)] = struct{}{}
	}

	levels, e := parseOptionLevelDesign(levelCells)
	if e != nil {
		return nil, fmt.Errorf("%s: %w", EquipmentUpgradeLevelPath, e)
	}
	if len(levels[0]) == 0 || len(levels[110]) == 0 {
		return nil, fmt.Errorf("%s: missing level curve 0 or 110", EquipmentUpgradeLevelPath)
	}
	cat.optionLevels = levels
	return cat, nil
}

func parseEquipmentUpgradeGroup(mode uint32, tokens []pvf.Token) (EquipmentUpgradeGroup, error) {
	group := EquipmentUpgradeGroup{Mode: mode, Upgrades: make(map[uint32]uint32)}
	upgradeList, err := textSingleBlock(tokens, "upgrade list")
	if err != nil {
		return group, err
	}
	pairs, err := textBlockInts(upgradeList)
	if err != nil {
		return group, err
	}
	if len(pairs) == 0 || len(pairs)%2 != 0 {
		return group, fmt.Errorf("invalid upgrade list length %d", len(pairs))
	}
	for i := 0; i < len(pairs); i += 2 {
		src, dst := pairs[i], pairs[i+1]
		if src <= 0 || dst <= 0 || src == dst {
			return group, fmt.Errorf("invalid upgrade pair %d -> %d", src, dst)
		}
		if _, exists := group.Upgrades[uint32(src)]; exists {
			return group, fmt.Errorf("duplicate upgrade source %d", src)
		}
		group.Upgrades[uint32(src)] = uint32(dst)
	}

	requiredItems, err := textSingleBlock(tokens, "required item")
	if err != nil {
		return group, err
	}
	costVals, err := textBlockInts(requiredItems)
	if err != nil {
		return group, err
	}
	if len(costVals) == 0 || len(costVals)%2 != 0 {
		return group, fmt.Errorf("invalid required item length %d", len(costVals))
	}
	for i := 0; i < len(costVals); i += 2 {
		item, count := costVals[i], costVals[i+1]
		if item < 0 || count <= 0 {
			return group, fmt.Errorf("invalid required item row %d %d", item, count)
		}
		group.Costs = append(group.Costs, EquipmentUpgradeCost{Item: uint32(item), Count: uint32(count)})
	}

	if exp, ok, e := textOptionalInt(tokens, "required option exp"); e != nil {
		return group, e
	} else if ok {
		if exp < 0 {
			return group, fmt.Errorf("negative required option exp %d", exp)
		}
		group.RequiredExperience = uint64(exp)
	}
	if level, ok, e := textOptionalInt(tokens, "required option level"); e != nil {
		return group, e
	} else if ok {
		if level < 0 {
			return group, fmt.Errorf("negative required option level %d", level)
		}
		group.RequiredOptionLevel = level
	}
	return group, nil
}

func parseOptionLevelDesign(cells []pvf.Token) (map[int32][]OptionLevelThreshold, error) {
	blocks, err := textBlocks(cells, "random option level design info")
	if err != nil {
		return nil, err
	}
	out := make(map[int32][]OptionLevelThreshold, len(blocks))
	for _, block := range blocks {
		if len(block) == 0 || block[0].Type != 0 {
			return nil, fmt.Errorf("invalid random option level curve key")
		}
		key := block[0].Value
		if _, exists := out[key]; exists {
			return nil, fmt.Errorf("duplicate random option level curve %d", key)
		}
		var curve []OptionLevelThreshold
		for i := 1; i < len(block); {
			if block[i].Type != 0 {
				return nil, fmt.Errorf("invalid level token in curve %d", key)
			}
			level := block[i].Value
			i++
			if i >= len(block) {
				return nil, fmt.Errorf("missing experience after level %d in curve %d", level, key)
			}
			var exp uint64
			switch {
			case block[i].Type == 0:
				exp = uint64(uint32(block[i].Value))
				i++
			case block[i].Type == 9 && i+1 < len(block) && block[i+1].Type == 9:
				exp = uint64(uint32(block[i].Value))<<32 | uint64(uint32(block[i+1].Value))
				i += 2
			default:
				return nil, fmt.Errorf("invalid experience token after level %d in curve %d", level, key)
			}
			if len(curve) > 0 {
				prev := curve[len(curve)-1]
				if level <= prev.Level || exp < prev.Experience {
					return nil, fmt.Errorf("non-increasing growth threshold in curve %d at level %d", key, level)
				}
			}
			curve = append(curve, OptionLevelThreshold{Level: level, Experience: exp})
		}
		if len(curve) == 0 {
			return nil, fmt.Errorf("empty random option level curve %d", key)
		}
		out[key] = curve
	}
	return out, nil
}

func (c *EquipmentUpgradeCatalog) Group(mode uint32) (EquipmentUpgradeGroup, bool) {
	if c == nil {
		return EquipmentUpgradeGroup{}, false
	}
	group, ok := c.Groups[mode]
	return group, ok
}

// OptionLevel mirrors PvfOptionSystemsCatalog.Level: level 110 equipment uses
// curve 110, everything else curve 0; when no threshold fits, LastOrDefault
// means level 0.
func (c *EquipmentUpgradeCatalog) OptionLevel(equipmentMinLevel int32, experience uint64) int32 {
	if c == nil {
		return 0
	}
	key := int32(0)
	if equipmentMinLevel == 110 {
		key = 110
	}
	curve := c.optionLevels[key]
	level := int32(0)
	for _, threshold := range curve {
		if threshold.Experience <= experience {
			level = threshold.Level
		} else {
			break
		}
	}
	return level
}

// Equipment resolves an equipment script through the base catalog and extracts
// the rule, usable job tokens and the [is not NewRandomOption] marker needed by
// op2135 validation.
func (c *EquipmentUpgradeCatalog) Equipment(item uint32) (EquipmentUpgradeEquipment, bool) {
	if c == nil || c.Base == nil {
		return EquipmentUpgradeEquipment{}, false
	}
	rule, err := c.Base.EquipmentRule(item)
	if err != nil {
		return EquipmentUpgradeEquipment{}, false
	}
	script, err := c.Base.EquipmentScript(item)
	if err != nil {
		return EquipmentUpgradeEquipment{}, false
	}
	var jobs []string
	for _, t := range section(script.Cells, "[usable job]") {
		if t.Type == 6 && t.Text != "" {
			jobs = append(jobs, t.Text)
		}
	}
	return EquipmentUpgradeEquipment{
		Rule:                 rule,
		Jobs:                 jobs,
		IsNotNewRandomOption: hasSection(script.Cells, "[is not NewRandomOption]"),
	}, true
}

func (c *EquipmentUpgradeCatalog) HasStackable(item uint32) bool {
	if c == nil || c.Base == nil {
		return false
	}
	return c.Base.HasStackable(item)
}

// StackableKind returns the [stackable type] token of a stackable script. It
// intentionally validates only the existence/type of the definition, not the
// full op80 section whitelist (material 10361514 carries extra client sections
// that op80 rejects).
func (c *EquipmentUpgradeCatalog) StackableKind(item uint32) (string, bool) {
	if c == nil || c.Base == nil {
		return "", false
	}
	def, ok := c.Base.StackableDef(item)
	if !ok {
		return "", false
	}
	return def.Kind, true
}

func tokenizeTextScript(text string) ([]pvf.Token, error) {
	text = strings.TrimPrefix(text, "\ufeff")
	var out []pvf.Token
	for i := 0; i < len(text); {
		c := text[i]
		switch c {
		case ' ', '\t', '\r', '\n', 0:
			i++
			continue
		case '[':
			j := strings.IndexByte(text[i:], ']')
			if j < 0 {
				return nil, fmt.Errorf("unclosed text section at byte %d", i)
			}
			out = append(out, pvf.Token{Type: 3, Text: text[i : i+j+1]})
			i += j + 1
		default:
			if c == '-' || (c >= '0' && c <= '9') {
				start := i
				if c == '-' {
					i++
				}
				for i < len(text) && text[i] >= '0' && text[i] <= '9' {
					i++
				}
				raw := text[start:i]
				v, err := strconv.ParseInt(raw, 10, 32)
				if err != nil {
					return nil, fmt.Errorf("invalid text integer %q at byte %d", raw, start)
				}
				out = append(out, pvf.Token{Type: 0, Value: int32(v)})
				continue
			}
			start := i
			for i < len(text) && text[i] != ' ' && text[i] != '\t' && text[i] != '\r' && text[i] != '\n' && text[i] != 0 && text[i] != '[' && text[i] != ']' {
				i++
			}
			if start == i {
				i++
				continue
			}
			out = append(out, pvf.Token{Type: 6, Text: text[start:i]})
		}
	}
	return out, nil
}

func textLabel(t pvf.Token) (label string, closing bool, ok bool) {
	if t.Type != 3 {
		return "", false, false
	}
	s := strings.TrimSpace(t.Text)
	if len(s) < 2 || s[0] != '[' || s[len(s)-1] != ']' {
		return "", false, false
	}
	inner := strings.TrimSpace(s[1 : len(s)-1])
	if strings.HasPrefix(inner, "/") {
		return strings.ToLower(strings.TrimSpace(inner[1:])), true, true
	}
	return strings.ToLower(inner), false, true
}

func textBlocks(tokens []pvf.Token, name string) ([][]pvf.Token, error) {
	want := strings.ToLower(strings.TrimSpace(name))
	var out [][]pvf.Token
	for i := 0; i < len(tokens); i++ {
		label, closing, ok := textLabel(tokens[i])
		if !ok || closing || label != want {
			continue
		}
		start := i + 1
		depth := 1
		j := i + 1
		for ; j < len(tokens); j++ {
			l2, c2, ok2 := textLabel(tokens[j])
			if !ok2 || l2 != want {
				continue
			}
			if c2 {
				depth--
				if depth == 0 {
					break
				}
			} else {
				depth++
			}
		}
		if depth != 0 {
			return nil, fmt.Errorf("unclosed [%s]", name)
		}
		out = append(out, tokens[start:j])
		i = j
	}
	return out, nil
}

func textSingleBlock(tokens []pvf.Token, name string) ([]pvf.Token, error) {
	blocks, err := textBlocks(tokens, name)
	if err != nil {
		return nil, err
	}
	if len(blocks) != 1 {
		return nil, fmt.Errorf("[%s] block count = %d, want 1", name, len(blocks))
	}
	return blocks[0], nil
}

func textBlockInts(tokens []pvf.Token) ([]int32, error) {
	out := make([]int32, 0, len(tokens))
	for _, t := range tokens {
		if t.Type != 0 {
			return nil, fmt.Errorf("expected integer token, got type %d %q", t.Type, t.Text)
		}
		out = append(out, t.Value)
	}
	return out, nil
}

// textSections splits flat text-script sections: every opening [name] owns
// the integer/text tokens following it until the next tag. PVF text scalars
// such as "[required option exp] 0" have no closing tag, while block tags
// such as "[upgrade list] ... [/upgrade list]" close before the next tag; both
// are handled because a closing tag is itself a section boundary.
func textSections(tokens []pvf.Token) []struct {
	name   string
	values []pvf.Token
} {
	var out []struct {
		name   string
		values []pvf.Token
	}
	for i := 0; i < len(tokens); i++ {
		label, closing, ok := textLabel(tokens[i])
		if !ok || closing {
			continue
		}
		j := i + 1
		for j < len(tokens) && tokens[j].Type != 3 {
			j++
		}
		out = append(out, struct {
			name   string
			values []pvf.Token
		}{name: label, values: tokens[i+1 : j]})
		i = j - 1
	}
	return out
}

func textOptionalInt(tokens []pvf.Token, name string) (int32, bool, error) {
	want := strings.ToLower(strings.TrimSpace(name))
	first := int32(0)
	found := false
	for _, section := range textSections(tokens) {
		if section.name != want {
			continue
		}
		if len(section.values) != 1 || section.values[0].Type != 0 {
			return 0, false, fmt.Errorf("invalid [%s]", name)
		}
		if !found {
			first = section.values[0].Value
			found = true
		} else if section.values[0].Value != first {
			return 0, false, fmt.Errorf("conflicting [%s]", name)
		}
	}
	return first, found, nil
}
