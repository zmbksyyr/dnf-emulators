package catalog

import (
	"dnflocal/internal/pvf"
	"fmt"
	"math"
)

func (g Gameplay) ClearDisabled(d Dungeon) bool {
	for _, t := range d.Source.Cells {
		if t.Text == "[disable clear reward]" {
			return true
		}
	}
	return false
}
func rewardNumber(t pvf.Token) (float64, error) {
	v := float64(t.Value)
	if t.Type == 2 {
		v = float64(t.Number)
	} else if t.Type != 0 {
		return 0, fmt.Errorf("non-numeric reward rule")
	}
	if math.IsNaN(v) || math.IsInf(v, 0) || v < 0 {
		return 0, fmt.Errorf("invalid reward rate")
	}
	return v, nil
}

// ClearExperience follows 90CN's base-table, weight and difficulty formula.
// Rates and level data come exclusively from the retained current PVF.
// Score/card rewards are separate from this base experience component.
func (g Gameplay) ClearExperience(d Dungeon) (uint32, error) {
	if g.ClearDisabled(d) {
		return 0, nil
	}
	base := section(g.Rules["n_quest/questparameter.etc"].Cells, "[exp reward table]")
	at := (int(d.Basis) - 1) * 2
	if d.Basis < 1 || at+1 >= len(base) || base[at+1].Type != 0 || base[at+1].Value != -1 {
		return 0, fmt.Errorf("clear experience basis missing")
	}
	exp, e := rewardNumber(base[at])
	if e != nil {
		return 0, e
	}
	rates := section(g.Rules["etc/(r)serverparameter.etc"].Cells, "[dungeon difficulty exp bonusrate]")
	if len(rates) == 0 {
		return 0, fmt.Errorf("source clear difficulty rate missing")
	}
	rate, e := rewardNumber(rates[0])
	if e != nil {
		return 0, e
	}
	weight := 1.0 //90CN neutral weight when the optional dungeon field is absent.
	if v := section(d.Source.Cells, "[experience increasing point]"); len(v) > 0 {
		if len(v) != 1 {
			return 0, fmt.Errorf("invalid dungeon experience weight")
		}
		weight, e = rewardNumber(v[0])
		if e != nil {
			return 0, e
		}
	}
	result := math.Floor(exp * rate * weight)
	if result > math.MaxUint32 {
		return 0, fmt.Errorf("clear experience overflow")
	}
	return uint32(result), nil
}
