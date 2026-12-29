package catalog

import (
	"sort"
	"testing"
)

// 2026-09-16 用户实测(角色 10,隔离库):存档里有免费被动技能 A(前置技能 B rank 1)
// 而 B 为 0,全表复核让该角色任何技能都学不了(CMD29 一律拒绝,客户端确认后显示 0 级)。
// 依赖检查只针对本次改动:学别的技能不受既有不一致影响;把别人依赖的技能降到
// 要求以下仍然拒绝;不带 changed 时保持全表复核。不写死技能 ID,从当前 PVF 里找
// 一对"前置只有一项且要求 rank 1"的技能。
func TestSkillDependencyValidationOnlyGuardsChangedSkills(t *testing.T) {
	const source = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	starter, err := LoadStarter("../../../data/catalog/starter.json", source)
	if err != nil {
		t.Fatal(err)
	}
	for _, p := range starter.Professions {
		var dependent, prerequisite, other uint16
		ids := make([]int, 0, len(p.SkillDefinitions))
		for id := range p.SkillDefinitions {
			ids = append(ids, int(id))
		}
		sort.Ints(ids)
		for _, raw := range ids {
			id := uint16(raw)
			v := section(p.SkillDefinitions[id].Cells, "[pre required skill]")
			if len(v) == 2 && v[0].Type == 0 && v[1].Type == 0 && v[1].Value == 1 && v[0].Value > 0 {
				// 前置技能自身不能再有前置,否则第四步(补齐前置后再改它)会因链式前置失败。
				if base, ok := p.SkillDefinitions[uint16(v[0].Value)]; ok && len(section(base.Cells, "[pre required skill]")) == 0 {
					dependent, prerequisite = id, uint16(v[0].Value)
					break
				}
			}
		}
		if dependent == 0 {
			continue
		}
		for _, raw := range ids {
			id := uint16(raw)
			if id != dependent && id != prerequisite && len(section(p.SkillDefinitions[id].Cells, "[pre required skill]")) == 0 {
				other = id
				break
			}
		}
		if other == 0 {
			continue
		}
		t.Logf("%s: dependent %d prerequisite %d other %d", p.Job, dependent, prerequisite, other)
		levels := map[uint16]byte{dependent: 1, prerequisite: 0, other: 2}
		if err := p.ValidateSkillDependencies(levels, map[uint16]bool{other: true}); err != nil {
			t.Fatalf("%s: unrelated learning blocked by a stale dependency: %v", p.Job, err)
		}
		if err := p.ValidateSkillDependencies(levels, map[uint16]bool{prerequisite: true}); err == nil {
			t.Fatalf("%s: lowering a required skill below another learned skill's prerequisite must stay rejected", p.Job)
		}
		if err := p.ValidateSkillDependencies(levels, nil); err == nil {
			t.Fatalf("%s: full validation must still report the stale dependency", p.Job)
		}
		levels[prerequisite] = 1
		if err := p.ValidateSkillDependencies(levels, map[uint16]bool{prerequisite: true}); err != nil {
			t.Fatalf("%s: satisfied prerequisite rejected: %v", p.Job, err)
		}
		return
	}
	t.Skip("current PVF exposes no single-prerequisite skill pair")
}
