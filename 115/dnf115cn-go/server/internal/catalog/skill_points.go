package catalog

import "fmt"

// The current PVF [sp table] is (level, granted SP at that level),
// not an already cumulative balance. Missing levels must not become zero.
func (g Gameplay) LevelSP(level byte) (uint16, error) {
	rows := section(g.Rules["etc/sptable.etc"].Cells, "[sp table]")
	if level == 0 || len(rows) == 0 || len(rows)%2 != 0 {
		return 0, fmt.Errorf("invalid source SP table")
	}
	grants := map[int32]int32{}
	for i := 0; i < len(rows); i += 2 {
		a, b := rows[i], rows[i+1]
		if a.Type != 0 || b.Type != 0 || a.Value < 1 || b.Value < 0 {
			return 0, fmt.Errorf("invalid SP row")
		}
		if _, ok := grants[a.Value]; ok {
			return 0, fmt.Errorf("duplicate SP level")
		}
		grants[a.Value] = b.Value
	}
	total := uint64(0)
	for lv := int32(1); lv <= int32(level); lv++ {
		v, ok := grants[lv]
		if !ok {
			return 0, fmt.Errorf("level %d missing from PVF SP table", lv)
		}
		total += uint64(v)
	}
	if total > 65535 {
		return 0, fmt.Errorf("SP exceeds current wire range")
	}
	return uint16(total), nil
}
