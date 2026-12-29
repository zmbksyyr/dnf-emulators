package catalog

import (
	"dnflocal/internal/pvf"
	"fmt"
)

func ImportAICharacters(a *pvf.Archive, d *Dungeons) error {
	index, e := a.Tokens("list/aicharacter.lst")
	if e != nil {
		return e
	}
	paths, e := IndexedPaths(index)
	if e != nil {
		return e
	}
	for i := range d.Dungeons {
		for j := range d.Dungeons[i].Rooms {
			r := &d.Dungeons[i].Rooms[j]
			rows, e := aiCharacterRows(section(r.Source.Cells, "[ai character]"))
			if e != nil {
				return fmt.Errorf("%v in %s", e, r.Source.Path)
			}
			r.AICharacters = nil
			for _, row := range rows {
				s, e := ReadScript(a, paths[row.Template])
				if e != nil {
					return e
				}
				info := section(s.Cells, "[minimum info]")
				var nums []int32
				for _, t := range info {
					if t.Type == 0 {
						nums = append(nums, t.Value)
					}
				}
				if len(nums) < 5 || nums[4] < 1 || nums[4] > 255 {
					return fmt.Errorf("AI character level missing %d", row.Template)
				}
				r.AICharacters = append(r.AICharacters, AICharacter{
					Template: row.Template,
					Row:      uint32(row.Index),
					Level:    byte(nums[4]),
					Rank:     row.Rank,
					Friendly: row.Friendly,
					Source:   s,
				})
			}
		}
	}
	return nil
}

type aiCharacterRow struct {
	Index    int
	Template uint32
	Faction  string
	Rank     byte
	Friendly bool
}

// aiCharacterRows reads the [ai character] rows of one map.
//
// The tutorial rows are eight cells: template x y ? faction rank 0 0. Current
// odyssey rows (100016079_boss.map) insert [cinematic] between the faction and
// the rank, so the tag run is walked instead of assuming the tutorial stride.
// The rank is the last rank tag in that run and the faction is the first tag.
func aiCharacterRows(v []pvf.Token) ([]aiCharacterRow, error) {
	var out []aiCharacterRow
	for n, index := 0, 0; n < len(v); index++ {
		if n+4 >= len(v) {
			return nil, fmt.Errorf("invalid AI character rows")
		}
		for k := n; k < n+4; k++ {
			if v[k].Type != 0 {
				return nil, fmt.Errorf("invalid AI character rows")
			}
		}
		if v[n].Value <= 0 {
			return nil, fmt.Errorf("invalid source AI character")
		}
		tagStart, tagEnd := n+4, n+4
		for tagEnd < len(v) && v[tagEnd].Type == 6 {
			tagEnd++
		}
		if tagEnd-tagStart < 2 || tagEnd+1 >= len(v) || v[tagEnd].Type != 0 || v[tagEnd+1].Type != 0 {
			return nil, fmt.Errorf("invalid AI character rows")
		}
		faction := v[tagStart].Text
		friendly := faction == "[character]" || faction == "[neutral]"
		if !friendly && faction != "[monster]" {
			return nil, fmt.Errorf("unknown AI faction")
		}
		var rank byte
		ranked := false
		for t := tagStart; t < tagEnd; t++ {
			if value, ok := map[string]byte{"[normal]": 0, "[champion]": 1, "[super champion]": 2, "[boss]": 3}[v[t].Text]; ok {
				rank, ranked = value, true
			}
		}
		if !ranked {
			return nil, fmt.Errorf("unknown AI rank")
		}
		out = append(out, aiCharacterRow{Index: index, Template: uint32(v[n].Value), Faction: faction, Rank: rank, Friendly: friendly})
		n = tagEnd + 2
	}
	return out, nil
}
