package character

import "fmt"

// VariationGrowthPolicy is the owner's explicit deviation from the native
// third-awakening unlock. It contains no skills: profession, learning levels
// and variation choices still come from the current PVF skill definitions.
type VariationGrowthPolicy struct {
	UnlockLevel   byte   `json:"unlock_level"`
	FullLevel     byte   `json:"full_level"`
	InitialPoints uint16 `json:"initial_points"`
	FinalPoints   uint16 `json:"final_points"`
}

func (p *VariationGrowthPolicy) Validate() error {
	if p == nil {
		return nil
	}
	if p.UnlockLevel < 1 || p.FullLevel <= p.UnlockLevel || p.InitialPoints < 1 || p.FinalPoints < p.InitialPoints || p.FinalPoints > 5 {
		return fmt.Errorf("invalid VP growth policy (native Evolve wire capacity is five)")
	}
	return nil
}

func (p *VariationGrowthPolicy) total(st *State) uint16 {
	if p == nil {
		if variationUnlocked(st) {
			return 5
		}
		return 0
	}
	if st.Awakening == 3 || st.Level >= p.FullLevel {
		return p.FinalPoints
	}
	if st.Level < p.UnlockLevel {
		return 0
	}
	return p.InitialPoints + uint16(uint32(p.FinalPoints-p.InitialPoints)*uint32(st.Level-p.UnlockLevel)/uint32(p.FullLevel-p.UnlockLevel))
}

func (s *Service) variationUnlocked(st *State) bool {
	return s.Rules.VariationGrowth.total(st) > 0
}

func (p *VariationGrowthPolicy) balances(st *State) [2]uint16 {
	want := st.TechniquePoints
	total := p.total(st)
	for tree := range want {
		if tree == 1 && (st.SkillTreeType < 1 || st.SkillTreeType > 2) {
			continue
		}
		used := activeEvolutions(st.SkillVariations[tree].Options)
		want[tree] = 0
		if used <= int(total) {
			want[tree] = total - uint16(used)
		}
	}
	return want
}

func (s *Service) syncVariationGrowth(st *State) {
	if s.Rules.VariationGrowth == nil {
		return
	}
	st.TechniquePoints = s.Rules.VariationGrowth.balances(st)
	if s.variationUnlocked(st) {
		fillVariationSlots(&st.SkillVariations[0])
		if st.SkillTreeType == 1 || st.SkillTreeType == 2 {
			fillVariationSlots(&st.SkillVariations[1])
		}
	}
}
