package catalog

import "fmt"

// LearningRule validates the current unadvanced SP skill definition. Unknown
// prerequisite/cost forms are errors, never free skill grants.
func (p Profession) SkillLearningCost(id uint16, from, to, floor, characterLevel, growth byte, levels map[uint16]byte) (uint32, error) {
	d, ok := p.SkillDefinitions[id]
	if !ok {
		return 0, fmt.Errorf("skill absent from this PVF profession")
	}
	if to < floor {
		return 0, fmt.Errorf("cannot remove source initial grant")
	}
	if from == to {
		return 0, nil
	}
	maximum := section(d.Cells, "[growtype maximum level]")
	if int(growth) >= len(maximum) || maximum[growth].Type != 0 || maximum[growth].Value == 0 || int32(to) > maximum[growth].Value {
		return 0, fmt.Errorf("skill not allowed for current growth")
	}
	kind := section(d.Cells, "[type]")
	if len(kind) != 1 || (kind[0].Text != "[active]" && kind[0].Text != "[passive]") {
		return 0, fmt.Errorf("unresolved skill type")
	}
	if len(section(d.Cells, "[custom over icon]")) != 0 {
		return 0, fmt.Errorf("system controls cannot be purchased")
	}
	for _, t := range d.Cells {
		if t.Type == 3 && (t.Text == "[need tp]" || t.Text == "[consume tp]" || t.Text == "[tp cost]") {
			return 0, fmt.Errorf("TP learning requires separate source rules")
		}
	}
	required := section(d.Cells, "[required level]")
	interval := section(d.Cells, "[required level range]")
	if len(required) != 1 || required[0].Type != 0 {
		return 0, fmt.Errorf("skill purchase level absent")
	}
	step := int32(0)
	if len(interval) > 0 {
		if len(interval) != 1 || interval[0].Type != 0 || interval[0].Value < 0 {
			return 0, fmt.Errorf("unsupported skill level interval")
		}
		step = interval[0].Value
	} else if maximum[growth].Value > 1 {
		return 0, fmt.Errorf("multi-level skill interval absent")
	}
	if to > from && required[0].Value+int32(to-1)*step > int32(characterLevel) {
		return 0, fmt.Errorf("character level too low for requested rank")
	}
	need := section(d.Cells, "[pre required skill]")
	if len(need)%2 != 0 {
		return 0, fmt.Errorf("unsupported prerequisite skill shape")
	}
	if to > 0 {
		for i := 0; i < len(need); i += 2 {
			if need[i].Type != 0 || need[i+1].Type != 0 || need[i].Value <= 0 || need[i].Value > 65535 || need[i+1].Value < 0 {
				return 0, fmt.Errorf("invalid prerequisite")
			}
			if int32(levels[uint16(need[i].Value)]) < need[i+1].Value {
				return 0, fmt.Errorf("prerequisite skill not learned")
			}
		}
	}
	cost := section(d.Cells, "[purchase cost]")
	if len(cost) == 0 {
		return 0, fmt.Errorf("skill SP cost absent")
	}
	var sum uint32
	for rank := int(floor) + 1; rank <= int(to); rank++ {
		index := 0
		if len(cost) > 1 {
			index = rank - 1
		}
		if index >= len(cost) || cost[index].Type != 0 || cost[index].Value < 0 {
			return 0, fmt.Errorf("invalid per-rank SP cost")
		}
		sum += uint32(cost[index].Value)
	}
	if sum > 65535 {
		return 0, fmt.Errorf("SP cost overflow")
	}
	return sum, nil
}

// ValidateSkillDependencies 检查本次改动后的等级表:每个已学技能(rank>0)的
// `[pre required skill]` 都必须满足。changed 非空时只检查"前置指向本次改动技能"
// 的依赖(即降级不能低于其他已学技能的前置要求);升级技能自身的前置已由
// SkillLearningCost 检查。不再对与本次无关的既有条目复核——2026-09-16 用户实测
// (角色 10,女鬼剑,隔离库)存档里有免费被动 304(前置 273 rank 1)而 273 为 0,
// 全表复核让该角色任何技能都学不了(CMD29 一律 `00 02 00`,客户端确认后显示 0 级)。
func (p Profession) ValidateSkillDependencies(levels map[uint16]byte, changed map[uint16]bool) error {
	for id, level := range levels {
		if level == 0 {
			continue
		}
		d, ok := p.SkillDefinitions[id]
		if !ok {
			return fmt.Errorf("unknown learned skill")
		}
		v := section(d.Cells, "[pre required skill]")
		if len(v)%2 != 0 {
			return fmt.Errorf("unresolved learned prerequisite")
		}
		for i := 0; i < len(v); i += 2 {
			if v[i].Type != 0 || v[i+1].Type != 0 || v[i].Value <= 0 || v[i].Value > 65535 {
				return fmt.Errorf("invalid learned prerequisite")
			}
			if changed != nil && !changed[uint16(v[i].Value)] && !changed[id] {
				continue
			}
			if int32(levels[uint16(v[i].Value)]) < v[i+1].Value {
				return fmt.Errorf("another learned skill requires this rank: skill %d rank %d needs skill %d rank %d (has %d)", id, level, v[i].Value, v[i+1].Value, levels[uint16(v[i].Value)])
			}
		}
	}
	return nil
}
