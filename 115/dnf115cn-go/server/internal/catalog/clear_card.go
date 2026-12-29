package catalog

import (
	"fmt"
)

// ClearCardGold is the ordinary clear-reward gold calculation consumed by
// the settlement path. Stage78 G2 confirmed the old 1.1.0 ClearGold call at
// main 0x1409886c9; trigger conditions around that call are not fully open
// in the 77/78 reports, so the existing settlement trigger (Normal, no quest,
// not ClearDisabled) is preserved. Difficulty 0 is the current normal session
// mode; RollClearGold exposes the full 0..4 difficulty array.
func (g Gameplay) ClearCardGold(d Dungeon) (uint32, error) {
	return g.RollClearGold(d, 0, nil)
}

func (g Gameplay) FreeClearCard(d Dungeon) (uint32, error) {
	if g.ClearDisabled(d) {
		return 0, nil
	}
	rule, ok := g.Rules["etc/itemdropinfo_clearreward.etc"]
	if !ok {
		return 0, fmt.Errorf("current clear card rules not imported")
	}
	// Current default profile uses level intervals and two probability fields.
	// Interpret only the ordinary item profile; special dungeon profiles must
	// retain their own parser instead of falling back to the default.
	typ := section(d.Source.Cells, "[dungeon type]")
	if len(typ) > 0 && (len(typ) != 1 || typ[0].Value != 0) {
		return 0, fmt.Errorf("special dungeon card profile not projected")
	}
	rows := section(rule.Cells, "[drop prob]")
	inDefault := false
	for i := 0; i < len(rows); {
		if rows[i].Type == 6 {
			inDefault = rows[i].Text == "default"
			i++
			continue
		}
		if i+4 > len(rows) {
			return 0, fmt.Errorf("clear card rate tuple incomplete")
		}
		v := rows[i : i+4]
		i += 4
		for _, x := range v {
			if x.Type != 0 {
				return 0, fmt.Errorf("clear card rate tuple malformed")
			}
		}
		if !inDefault || d.Basis < v[0].Value || d.Basis > v[1].Value {
			continue
		}
		if v[2].Value < 0 || v[2].Value > 10000 || v[3].Value != 0 {
			return 0, fmt.Errorf("clear card special rate unsupported")
		}
		roll, e := sourceRoll(10000)
		if e != nil {
			return 0, e
		}
		if roll >= uint64(v[2].Value) {
			return 0, nil
		}
		if d.Basis < 1 || d.Basis > 255 {
			return 0, fmt.Errorf("card level outside source range")
		}
		return g.PickDrop(rule, byte(d.Basis), 0, false)
	}
	return 0, fmt.Errorf("clear card source level absent")
}
