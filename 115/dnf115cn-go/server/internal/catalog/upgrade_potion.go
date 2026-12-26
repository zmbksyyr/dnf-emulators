package catalog

import (
	"fmt"
	"math"
	"strings"
	"time"

	"dnflocal/internal/pvf"
)

const (
	UpgradePotionUsualTag   = "[item upgrad buff usual upgrade]"
	UpgradePotionAmplifyTag = "[item upgrad buff amplify upgrade]"
	UpgradePotionMaxBonus   = 100000
)

// UpgradePotionRule mirrors Cn110UpgradePotions.Rule (recovered CN 1.0.3).
type UpgradePotionRule struct {
	Mode       UpgradeMode
	Item       uint32
	Group      int
	Bonus      int
	DurationMs int
}

var upgradePotionAllowedSections = map[string]bool{
	"[stackable type]": true, "[name]": true, "[name2]": true, "[explain]": true,
	"[explain alpha]": true, "[flavor text]": true, "[grade]": true, "[rarity]": true,
	"[icon]": true, "[field image]": true, "[icon marks]": true, "[attach type]": true,
	"[item category]": true, "[minimum level]": true, "[usable job]": true,
	"[stack limit]": true, "[cool time]": true, "[cooltime group]": true,
	"[stat change duration]": true, "[cooltime maintenance]": true, "[effect maintenance]": true,
	"[action usable place]": true, "[action usable condition]": true, "[impossible contents]": true,
	"[expert type]": true, "[value]": true, "[price]": true, "[weight]": true,
	"[usable period]": true, "[move wav]": true, "[need material]": true,
	"[trade limit]": true, "[trade only auction]": true, "[hide booster info]": true,
	"[daily delete item]": true, "[fatiguetime monthly delete]": true, "[weekly delete item]": true,
	"[item group name]": true, "[inventory quick slot group]": true,
	"[purchase limit]": true, "[mileage item version]": true,
	"[cerashop detail info template]": true, "[creation rate]": true,
}

var upgradePotionForbiddenSections = map[string]bool{
	"[hp recovery]": true, "[mp recovery]": true, "[cure]": true,
	"[sanity recovery]": true, "[active status recovery]": true,
	"[package data]": true, "[action usable dungeon]": true,
	"[excluded dungeon]": true, "[exclusive dungeon]": true,
	"[action usable condition]": false, // checked separately
}

func potionSingleInt(cells []pvf.Token, tag string) (int, bool, error) {
	vals := section(cells, tag)
	if len(vals) == 0 {
		return 0, false, nil
	}
	if len(vals) != 1 {
		return 0, true, fmt.Errorf("%s has %d values, want 1", tag, len(vals))
	}
	n, err := amplTokenInt(vals[0])
	if err != nil {
		return 0, true, fmt.Errorf("%s: %w", tag, err)
	}
	return int(n), true, nil
}

func potionInts(cells []pvf.Token, tag string) ([]int, bool, error) {
	vals := section(cells, tag)
	if len(vals) == 0 {
		return nil, false, nil
	}
	out := make([]int, 0, len(vals))
	for _, t := range vals {
		n, err := amplTokenInt(t)
		if err != nil {
			return nil, true, fmt.Errorf("%s: %w", tag, err)
		}
		out = append(out, int(n))
	}
	return out, true, nil
}

func potionTexts(cells []pvf.Token, tag string) ([]string, bool, error) {
	vals := section(cells, tag)
	if len(vals) == 0 {
		return nil, false, nil
	}
	out := make([]string, 0, len(vals))
	for _, t := range vals {
		if t.Type != 6 {
			return nil, true, fmt.Errorf("%s has non-text token type=%d", tag, t.Type)
		}
		out = append(out, strings.TrimSpace(t.Text))
	}
	return out, true, nil
}

// UpgradePotionRule parses an upgrade-potion stackable script. matched=false
// (err=nil) means the item is a normal stackable, not an upgrade potion.
func (c *UpgradeTicketCatalog) UpgradePotionRule(item uint32) (UpgradePotionRule, bool, error) {
	if c == nil || c.archive == nil || item == 0 {
		return UpgradePotionRule{}, false, nil
	}
	if _, ok := c.stackablePaths[item]; !ok {
		return UpgradePotionRule{}, false, nil
	}
	script, err := c.StackableScript(item)
	if err != nil {
		return UpgradePotionRule{}, false, fmt.Errorf("upgrade potion: load %d: %w", item, err)
	}
	stackCells := section(script.Cells, "[stackable type]")
	if len(stackCells) != 2 || stackCells[0].Type != 6 {
		return UpgradePotionRule{}, false, nil
	}
	tag := strings.TrimSpace(stackCells[0].Text)
	var mode UpgradeMode
	switch tag {
	case UpgradePotionUsualTag:
		mode = UpgradeModeReinforce
	case UpgradePotionAmplifyTag:
		mode = UpgradeModeAmplify
	default:
		return UpgradePotionRule{}, false, nil
	}
	bonus64, err := amplTokenInt(stackCells[1])
	if err != nil || bonus64 < 1 || bonus64 > UpgradePotionMaxBonus {
		return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: invalid bonus in [stackable type]")
	}
	for i, t := range script.Cells {
		if t.Type != 3 || strings.HasPrefix(t.Text, "[/") || t.Text == "" || t.Text == "[" || t.Text == "]" {
			continue
		}
		if upgradePotionForbiddenSections[t.Text] {
			return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: forbidden section %s at cell %d", t.Text, i)
		}
		if !upgradePotionAllowedSections[t.Text] {
			return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: unhandled section %s at cell %d", t.Text, i)
		}
	}
	if len(section(script.Cells, "[usable period]")) != 0 {
		n, _, err := potionSingleInt(script.Cells, "[usable period]")
		if err != nil || n <= 0 {
			return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: invalid [usable period]")
		}
	}
	if len(section(script.Cells, "[daily delete item]")) != 0 {
		n, _, err := potionSingleInt(script.Cells, "[daily delete item]")
		if err != nil || n <= 0 {
			return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: invalid [daily delete item]")
		}
	}
	if cells := section(script.Cells, "[need material]"); len(cells) != 0 {
		if len(cells)%2 != 0 {
			return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: [need material] not pairs")
		}
		for i := 0; i < len(cells); i += 2 {
			mat, err := amplTokenInt(cells[i])
			if err != nil || mat <= 0 {
				return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: invalid need material item")
			}
			cnt, err := amplTokenInt(cells[i+1])
			if err != nil || cnt <= 0 {
				return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: invalid need material count")
			}
		}
	}
	if cells := section(script.Cells, "[action usable condition]"); len(cells) != 0 {
		if item != 490001533 && item != 490001534 {
			return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: unsupported [action usable condition]")
		}
		joined := make([]string, 0, len(cells))
		for _, t := range cells {
			if t.Type == 3 && (strings.EqualFold(t.Text, "[/action usable condition]") || strings.EqualFold(t.Text, "[action usable condition]")) {
				continue
			}
			if t.Type == 6 {
				joined = append(joined, strings.ToLower(strings.TrimSpace(t.Text)))
			} else if t.Type == 3 {
				joined = append(joined, strings.ToLower(t.Text))
			}
		}
		if strings.Join(joined, "") != "[guildmember]" {
			return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: unsupported [action usable condition]")
		}
	}
	statCells := section(script.Cells, "[stat change duration]")
	if len(statCells) != 2 || statCells[1].Type != 6 {
		return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: invalid [stat change duration]")
	}
	duration, err := amplTokenInt(statCells[0])
	if err != nil || duration < 1 || duration > math.MaxInt32-999 {
		return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: invalid duration")
	}
	if strings.TrimSpace(statCells[1].Text) != "myself" {
		return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: [stat change duration] target must be myself")
	}
	cooldownMS := CooldownMilliseconds(script)
	if cooldownMS != int(duration) {
		return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: cooldown %d != duration %d", cooldownMS, duration)
	}
	group64, hasGroup, err := potionSingleInt(script.Cells, "[cooltime group]")
	if err != nil || !hasGroup || group64 < 0 {
		return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: invalid [cooltime group]")
	}
	cm, hasCM, err := potionInts(script.Cells, "[cooltime maintenance]")
	if err != nil || !hasCM || len(cm) != 3 || cm[0] != 1 || cm[1] != 1 || cm[2] != 1 {
		return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: invalid [cooltime maintenance]")
	}
	em, hasEM, err := potionInts(script.Cells, "[effect maintenance]")
	if err != nil || !hasEM || len(em) != 4 || em[0] != 1 || em[1] != 1 || em[2] != 1 || em[3] != 0 {
		return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: invalid [effect maintenance]")
	}
	places, hasPlaces, err := potionTexts(script.Cells, "[action usable place]")
	if err != nil || !hasPlaces || len(places) == 0 {
		return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: invalid [action usable place]")
	}
	hasVillage := false
	for _, p := range places {
		switch p {
		case "[village]":
			hasVillage = true
		case "[seria room]", "[dont use assult]":
		default:
			return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: unsupported place %s", p)
		}
	}
	if !hasVillage {
		return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: [village] place required")
	}
	if experts, has, err := potionTexts(script.Cells, "[expert type]"); err != nil || (has && (len(experts) != 1 || experts[0] != "[alchemist]")) {
		if err != nil {
			return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: invalid [expert type]: %w", err)
		}
		return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: [expert type] must be [alchemist]")
	}
	if kinds, has, err := potionTexts(script.Cells, "[item category]"); err != nil || (has && len(kinds) > 0) {
		if err != nil {
			return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: invalid [item category]: %w", err)
		}
		for _, k := range kinds {
			if k != "using limit info" && k != "event" && k != "auction free" {
				return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: unsupported item category %s", k)
			}
		}
	}
	if imp, has, err := potionTexts(script.Cells, "[impossible contents]"); err != nil || has {
		if err != nil {
			return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: invalid [impossible contents]: %w", err)
		}
		for _, k := range imp {
			norm := strings.Trim(k, "[]")
			if norm != "charac cargo" && norm != "gift" && norm != "ban redeemitem" {
				return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: unsupported impossible content %s", k)
			}
		}
	}
	if limit, has, err := potionSingleInt(script.Cells, "[stack limit]"); err != nil || (has && limit != 1) {
		if err != nil {
			return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: invalid [stack limit]: %w", err)
		}
		return UpgradePotionRule{}, true, fmt.Errorf("upgrade potion: [stack limit] must be 1")
	}
	return UpgradePotionRule{Mode: mode, Item: item, Group: group64, Bonus: int(bonus64), DurationMs: int(duration)}, true, nil
}

// CheckUpgradePotionEligibility checks the base stackable constraints
// (quantity, level, job, expiry, place) after UpgradePotionRule parsing.
func (c *UpgradeTicketCatalog) CheckUpgradePotionEligibility(rule UpgradePotionRule, charLevel int, job string, quantity uint32, state212 []byte, now time.Time) error {
	if quantity == 0 {
		return fmt.Errorf("upgrade potion quantity is zero")
	}
	script, err := c.StackableScript(rule.Item)
	if err != nil {
		return fmt.Errorf("upgrade potion: load %d: %w", rule.Item, err)
	}
	if minLv, has, err := potionSingleInt(script.Cells, "[minimum level]"); err != nil {
		return fmt.Errorf("upgrade potion: invalid minimum level: %w", err)
	} else if has && charLevel < minLv {
		return fmt.Errorf("upgrade potion: character level %d below minimum %d", charLevel, minLv)
	}
	if len(state212) == 212 {
		exp := uint32(state212[56]) | uint32(state212[57])<<8 | uint32(state212[58])<<16 | uint32(state212[59])<<24
		if exp != 0 && exp != 0xffffffff && now.Unix() >= int64(exp) {
			return fmt.Errorf("upgrade potion instance expired")
		}
	}
	if cells := section(script.Cells, "[expiration date]"); len(cells) != 0 {
		if len(cells) != 1 || cells[0].Type != 6 {
			return fmt.Errorf("upgrade potion: invalid expiration date")
		}
		cst := time.FixedZone("CST", 8*3600)
		exp, err := time.ParseInLocation("2006-01-02 15:04:05", strings.TrimSpace(cells[0].Text), cst)
		if err != nil || now.After(exp) {
			return fmt.Errorf("upgrade potion expired")
		}
	}
	if cells := section(script.Cells, "[usable job]"); len(cells) != 0 {
		all, match := false, false
		for _, t := range cells {
			if t.Type != 6 {
				return fmt.Errorf("upgrade potion: invalid usable job list")
			}
			if t.Text == "[all]" {
				all = true
			}
			if t.Text == job {
				match = true
			}
		}
		if !all && !match {
			return fmt.Errorf("upgrade potion: job restriction")
		}
	}
	if cells := section(script.Cells, "[action usable place]"); len(cells) != 0 {
		ok := false
		for _, t := range cells {
			if t.Type == 6 && t.Text == "[village]" {
				ok = true
			}
		}
		if !ok {
			return fmt.Errorf("upgrade potion cannot be used in town")
		}
	}
	return nil
}
