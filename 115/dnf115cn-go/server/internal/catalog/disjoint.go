package catalog

import (
	"dnflocal/internal/pvf"
	"fmt"
	"math"
)

type DisjointReward struct {
	Template uint32
	Count    uint32
}

func tokenNumber(t pvf.Token) (float64, bool) {
	switch t.Type {
	case 0:
		return float64(t.Value), true
	case 2:
		return float64(t.Number), true
	default:
		return 0, false
	}
}

// ImportDisjoint reads the current PVF rule and only the stackable definitions
// directly referenced by its cube table. It does not invent material IDs.
func (g *Gameplay) ImportDisjoint(a *pvf.Archive) error {
	rule, e := ReadScript(a, "etc/disjoint.etc")
	if e != nil {
		return e
	}
	g.Rules[rule.Path] = rule
	var ids []uint32
	for i := 0; i+2 < len(rule.Cells); i++ {
		if rule.Cells[i].Type != 3 || rule.Cells[i].Text != "[cube index]" {
			continue
		}
		for j := i + 1; j < len(rule.Cells) && !(rule.Cells[j].Type == 3 && rule.Cells[j].Text == "[/cube index]"); j++ {
			if rule.Cells[j].Type == 0 && rule.Cells[j].Value > 0 {
				id := uint32(rule.Cells[j].Value)
				ids = append(ids, id)
			}
		}
	}
	raw, e := a.Tokens("list/stackable.lst")
	if e != nil {
		return e
	}
	paths, e := IndexedPaths(raw)
	if e != nil {
		return e
	}
	seen := map[uint32]bool{}
	for _, id := range ids {
		if seen[id] {
			continue
		}
		seen[id] = true
		if item := g.Items[id]; item.ID != 0 {
			continue
		}
		p, ok := paths[id]
		if !ok {
			return fmt.Errorf("PVF disjoint output %d absent from stackable index", id)
		}
		s, e := ResolveScript(a, p)
		if e != nil {
			return e
		}
		kind, limit := section(s.Cells, "[stackable type]"), section(s.Cells, "[stack limit]")
		if len(kind) < 1 || kind[0].Type != 6 || len(limit) > 1 || len(limit) == 1 && (limit[0].Type != 0 || limit[0].Value < 1) {
			return fmt.Errorf("PVF disjoint output %d at %s has invalid stack definition kind=%v limit=%v", id, p, kind, limit)
		}
		var stackLimit uint32
		if len(limit) == 1 {
			stackLimit = uint32(limit[0].Value)
		}
		g.Items[id] = Item{ID: id, Source: s, Kind: kind[0].Text, Stackable: true, StackLimit: stackLimit}
	}
	return nil
}

// DisjointEquipment resolves the base machine result from the current PVF's
// no-element cube row and level-group cube creation constants. Optional result
// families remain separate and are never substituted into this base result.
func (g Gameplay) DisjointEquipment(template uint32) (DisjointReward, error) {
	item, ok := g.Items[template]
	if !ok || item.Stackable {
		return DisjointReward{}, fmt.Errorf("source equipment is absent")
	}
	rule, ok := g.Rules["etc/disjoint.etc"]
	if !ok {
		return DisjointReward{}, fmt.Errorf("current PVF disjoint rule is absent")
	}
	rarityRows := section(item.Source.Cells, "[rarity]")
	levelRows := section(item.Source.Cells, "[minimum level]")
	valueRows := section(item.Source.Cells, "[value]")
	if len(valueRows) != 1 {
		valueRows = section(item.Source.Cells, "[price]")
	}
	if len(rarityRows) != 1 || rarityRows[0].Type != 0 || rarityRows[0].Value < 0 || rarityRows[0].Value > 9 || len(levelRows) != 1 || levelRows[0].Type != 0 || len(valueRows) != 1 {
		return DisjointReward{}, fmt.Errorf("source equipment disjoint fields are incomplete")
	}
	value, valid := tokenNumber(valueRows[0])
	if !valid || value <= 0 {
		return DisjointReward{}, fmt.Errorf("source equipment value is invalid")
	}
	var cubes []uint32
	for i := 0; i+2 < len(rule.Cells); i++ {
		if rule.Cells[i].Type == 3 && rule.Cells[i].Text == "[cube index]" && rule.Cells[i+1].Type == 6 && rule.Cells[i+1].Text == "[no element]" {
			for j := i + 2; j < len(rule.Cells) && rule.Cells[j].Type == 0; j++ {
				cubes = append(cubes, uint32(rule.Cells[j].Value))
			}
			break
		}
	}
	rarity := int(rarityRows[0].Value)
	if rarity >= len(cubes) || cubes[rarity] == 0 {
		return DisjointReward{}, fmt.Errorf("PVF cube row does not cover equipment rarity")
	}
	level := float64(levelRows[0].Value)
	var base, multiplier float64
	for i := 0; i+2 < len(rule.Cells); i++ {
		if rule.Cells[i].Type != 3 || rule.Cells[i].Text != "[group]" {
			continue
		}
		low, lok := tokenNumber(rule.Cells[i+1])
		high, hok := tokenNumber(rule.Cells[i+2])
		if !lok || !hok || level < low || level >= high {
			continue
		}
		for j := i + 3; j < len(rule.Cells); j++ {
			if rule.Cells[j].Type == 3 && (rule.Cells[j].Text == "[group]" || rule.Cells[j].Text == "[/disjoint lv group]") {
				break
			}
			if rule.Cells[j].Type != 3 || rule.Cells[j].Text != "[cube creation const]" || j+1+rarity+1 >= len(rule.Cells) {
				continue
			}
			base, lok = tokenNumber(rule.Cells[j+1])
			multiplier, hok = tokenNumber(rule.Cells[j+2+rarity])
			if !lok || !hok {
				return DisjointReward{}, fmt.Errorf("PVF cube constants are invalid")
			}
			break
		}
		break
	}
	if base <= 0 || multiplier <= 0 {
		return DisjointReward{}, fmt.Errorf("PVF disjoint level group is missing")
	}
	count := math.Floor(value * multiplier / base)
	if count < 1 {
		count = 1
	}
	if count > math.MaxUint32 {
		return DisjointReward{}, fmt.Errorf("PVF disjoint result is out of range")
	}
	return DisjointReward{Template: cubes[rarity], Count: uint32(count)}, nil
}
