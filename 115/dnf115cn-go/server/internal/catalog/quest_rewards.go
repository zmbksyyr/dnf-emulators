package catalog

import (
	"dnflocal/internal/pvf"
	"fmt"
	"math"
	"strings"
)

type QuestAward struct {
	Template, Amount uint32
	Durability       uint16
	StackLimit       uint32
	Stackable        bool
	Kind             string
}
type QuestReward struct {
	Expert           *ExpertInitial `json:",omitempty"`
	Experience, Gold uint32
	Items            []QuestAward
}

// checkedRewardMul preserves the original server's signed 64-bit overflow
// traps for experience calculation. Gold uses the original unchecked low
// product instead and does not call this helper.
func checkedRewardMul(a, b int64) (int64, bool) {
	if a == 0 || b == 0 {
		return 0, true
	}
	if a == math.MinInt64 && b == -1 || b == math.MinInt64 && a == -1 {
		return 0, false
	}
	p := a * b
	if p/b != a {
		return 0, false
	}
	return p, true
}

// QuestRewards follows the old 1.1.0 reward calculator, sub_1413F4D80
// (reverse stage 65, 阶段六十五-报告.md). In particular:
//   - T is [imagine level] when present, otherwise [level]; only non-epic
//     rewards with a set [ignore quest level 4 exp] override T with the role level.
//   - Experience uses exp_table[2*T] after validating exp_table[2*T+1] == -1,
//     and old edge semantics use roleLevel - T for the penalty bands.
//   - Epic fixed gold is the direct gold_table[T] qword. Non-epic gold is
//     enabled by a positive [gold multiple] or a type-0 record with count>0,
//     and count itself is not a multiplier.
//
// The runtime contents of the old server's ignore-level global penalty-band
// table were not established (its static image count is zero). The verified
// static path therefore keeps P0 without band overrides on that branch.
func QuestRewards(parameter Script, d QuestDefinition, level, job, grow byte, g Gameplay) (QuestReward, error) {
	var out QuestReward
	for _, tag := range []string{"[reward select int data]", "[reward selection int data]"} {
		if len(section(d.Script.Cells, tag)) > 0 {
			return out, fmt.Errorf("choice reward not yet resolved")
		}
	}
	typ := section(d.Script.Cells, "[reward type]")
	if len(typ) == 1 && typ[0].Text == "[expert job]" {
		if len(d.RewardCells) != 1 || d.RewardCells[0].Type != 0 || d.RewardCells[0].Value < 1 || d.RewardCells[0].Value > 4 {
			return out, fmt.Errorf("invalid expert reward")
		}
		out.Expert = &ExpertInitial{Type: byte(d.RewardCells[0].Value)}
		return out, nil // Profession assignment, not an item ID or implicit gold.
	}
	if len(typ) > 0 && (len(typ) != 1 || (typ[0].Text != "[item]" && typ[0].Text != "[none]")) {
		return out, fmt.Errorf("unsupported reward type")
	}
	if level == 0 {
		return out, fmt.Errorf("invalid reward level")
	}
	T := int64(d.MinimumLevel)
	if v := section(d.Script.Cells, "[imagine level]"); len(v) > 0 {
		if len(v) != 1 || v[0].Type != 0 {
			return out, fmt.Errorf("invalid imagine level")
		}
		T = int64(v[0].Value)
	}
	if T < 0 {
		return out, fmt.Errorf("negative reward level")
	}
	isEpic := false
	v := section(d.Script.Cells, "[grade]")
	if len(v) == 1 && v[0].Text == "[epic]" {
		isEpic = true
	}
	ignoreLevel := false
	if v = section(d.Script.Cells, "[ignore quest level 4 exp]"); len(v) > 0 {
		if len(v) != 1 || v[0].Type != 0 {
			return out, fmt.Errorf("invalid ignore quest level flag")
		}
		ignoreLevel = byte(v[0].Value) != 0
	}
	if !isEpic && ignoreLevel {
		T = int64(level)
	}
	basic := section(parameter.Cells, "[basic level penalty]")
	if len(basic) == 0 || basic[0].Type != 0 {
		return out, fmt.Errorf("basic level penalty absent")
	}
	penalty := int64(basic[0].Value)
	// Epic uses its own two bands. Ordinary non-epic rewards use the ordinary
	// bands; the ignore-level branch's runtime band table was not verified and
	// its established static image contributes no overrides.
	if isEpic || !ignoreLevel {
		prefix := ""
		if isEpic {
			prefix = "epic "
		}
		for _, band := range []string{"green level penalty", "grey level penalty"} {
			v = section(parameter.Cells, "["+prefix+band+"]")
			if len(v) != 3 || v[0].Type != 0 || v[1].Type != 0 || v[2].Type != 0 {
				return out, fmt.Errorf("invalid current penalty band")
			}
			diff := int64(level) - T
			if diff >= int64(v[0].Value) && diff <= int64(v[1].Value) {
				penalty = int64(v[2].Value)
			}
		}
	}
	expRows := section(parameter.Cells, "[exp reward table]")
	even, odd := 2*T, 2*T+1
	if even < 0 || odd >= int64(len(expRows)) || expRows[even].Type != 0 || expRows[odd].Type != 0 {
		return out, fmt.Errorf("invalid experience table row")
	}
	if expRows[odd].Value != -1 {
		return out, fmt.Errorf("invalid experience table sentinel")
	}
	goldRows := section(parameter.Cells, "[gold reward table]")
	if T >= int64(len(goldRows)) || goldRows[T].Type != 0 || goldRows[T].Value < 0 {
		return out, fmt.Errorf("invalid gold table row")
	}
	weight, weighted := int64(0), false
	v = section(d.Script.Cells, "[difficulty]")
	if len(v) > 1 {
		return out, fmt.Errorf("invalid difficulty")
	}
	if len(v) == 1 {
		rows := section(parameter.Cells, "[difficulty]")
		for i := 0; i+1 < len(rows); i += 2 {
			if strings.EqualFold(rows[i].Text, v[0].Text) {
				weight = int64(rows[i+1].Value)
				weighted = true // the old pair scan keeps the last match
			}
		}
		if !weighted {
			return out, fmt.Errorf("difficulty absent from PVF")
		}
	}
	exp := int64(0)
	if weighted {
		x1, ok := checkedRewardMul(int64(expRows[even].Value), weight)
		if !ok {
			return out, fmt.Errorf("experience weight overflow")
		}
		x2, ok := checkedRewardMul(x1, penalty)
		if !ok {
			return out, fmt.Errorf("experience penalty overflow")
		}
		exp = x2 / 10000
		if exp < 0 || exp > math.MaxUint32 {
			return out, fmt.Errorf("experience reward out of range")
		}
	}
	for _, a := range section(d.Script.Cells, "[attribute]") {
		if a.Text == "not give exp quest" {
			exp = 0
		}
	}
	multiple, multiplePositive := int64(100), false
	v = section(d.Script.Cells, "[gold multiple]")
	if len(v) > 0 {
		if len(v) != 1 || v[0].Type != 0 {
			return out, fmt.Errorf("invalid gold multiple")
		}
		if v[0].Value > 0 {
			multiple, multiplePositive = int64(v[0].Value), true
		}
	}
	gold := int64(0)
	cells := d.RewardCells
	for i := 0; i < len(cells); {
		if cells[i].Type != 0 || cells[i].Value < 0 {
			return out, fmt.Errorf("invalid reward item")
		}
		kind := int64(cells[i].Value)
		i++
		applies := true
		if i < len(cells) && cells[i].Type == 6 && cells[i].Text == "[job]" {
			if i+3 >= len(cells) {
				return out, fmt.Errorf("incomplete reward job tuple")
			}
			for j := 1; j <= 3; j++ {
				if cells[i+j].Type != 0 {
					return out, fmt.Errorf("invalid reward job tuple")
				}
			}
			jobA, jobB := cells[i+1].Value, cells[i+2].Value
			applies = (jobA < 0 || jobA == int32(job)) && (jobB < 0 || jobB == int32(grow))
			i += 3
		}
		if i >= len(cells) || cells[i].Type != 0 {
			return out, fmt.Errorf("invalid reward amount")
		}
		count := cells[i].Value
		i++
		if count < 0 {
			return out, fmt.Errorf("negative quest reward count")
		}
		if !applies {
			continue
		}
		if kind == 0 {
			if isEpic {
				if count != 0 {
					return out, fmt.Errorf("unsupported fixed gold marker")
				}
				// Epic fixed gold is the table qword itself: no multiplier or
				// level-penalty scaling.
				gold = int64(goldRows[T].Value)
			} else if multiplePositive || count > 0 {
				// The old order truncates after each division. Signed products
				// deliberately keep the original unchecked low-64-bit result.
				gold = (((int64(goldRows[T].Value) * multiple) / 100) * penalty) / 100
				if gold < 0 {
					gold = 0
				}
			} else {
				gold = 0
			}
			continue
		}
		if count == 0 {
			continue
		}
		id := uint32(kind)
		def, ok := g.Items[id]
		if !ok {
			return out, fmt.Errorf("reward item %d not imported", id)
		}
		if def.Stackable {
			if _, _, ok := StackableSlotRange(def.Kind); !ok {
				return out, fmt.Errorf("reward item %d kind %q has no sourced bag page", id, def.Kind)
			}
		}
		out.Items = append(out.Items, QuestAward{Template: id, Amount: uint32(count), Durability: def.Durability, StackLimit: def.StackLimit, Stackable: def.Stackable, Kind: def.Kind})
	}
	if gold > math.MaxUint32 {
		return out, fmt.Errorf("quest reward overflow")
	}
	out.Experience, out.Gold = uint32(exp), uint32(gold)
	return out, nil
}
func (g *Gameplay) ImportQuestEquipment(a *pvf.Archive, q QuestCatalog) error {
	paths, e := questItemPaths(a, "list/equipment.lst", "list/equipment_expire.lst")
	if e != nil {
		return e
	}
	for _, d := range q.Quests {
		for _, t := range d.RewardCells {
			if t.Type != 0 || t.Value <= 0 {
				continue
			}
			id := uint32(t.Value)
			p, ok := paths[id]
			if !ok {
				continue
			}
			if _, ok = g.Items[id]; ok {
				continue
			}
			s, e := ResolveScript(a, p)
			if e != nil {
				continue
			}
			def := Item{ID: id, Source: s}
			for _, v := range section(s.Cells, "[equipment type]") {
				if v.Type == 6 {
					def.Kind = v.Text
					break
				}
			}
			v := section(s.Cells, "[durability]")
			if len(v) == 1 && v[0].Value >= 0 && v[0].Value <= 65535 {
				def.Durability = uint16(v[0].Value)
			}
			v = section(s.Cells, "[minimum level]")
			if len(v) == 1 {
				def.MinimumLevel = v[0].Value
			}
			g.Items[id] = def
		}
	}
	return nil
}
