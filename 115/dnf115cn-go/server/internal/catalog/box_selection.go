package catalog

import (
	"fmt"
)

// The selection category is a pair of source bytes, not a profession index.
// Keep every row and tag to validate the complete client choice later.
type BoxChoice struct {
	Category, Subcategory byte
	Group                 string
	Rows                  [][]int32
}

func InspectBoxChoices(s Script) ([]BoxChoice, error) {
	kind := section(s.Cells, "[stackable type]")
	if len(kind) != 2 || kind[0].Text != "[booster selection]" {
		return nil, fmt.Errorf("not selection box")
	}
	var out []BoxChoice
	for i := 0; i < len(s.Cells); i++ {
		if s.Cells[i].Text != "[booster select category]" {
			continue
		}
		if i+3 >= len(s.Cells) {
			return nil, fmt.Errorf("short selection category")
		}
		a, b := s.Cells[i+1], s.Cells[i+2]
		if a.Type != 0 || b.Type != 0 || a.Value < 0 || a.Value > 255 || b.Value < 0 || b.Value > 255 {
			return nil, fmt.Errorf("invalid category pair")
		}
		start := i + 3
		end := start
		for end < len(s.Cells) && s.Cells[end].Text != "[/booster select category]" {
			end++
		}
		if end == len(s.Cells) {
			return nil, fmt.Errorf("unterminated category")
		}
		v := s.Cells[start:end]
		if len(v) < 2 {
			return nil, fmt.Errorf("empty selection category")
		}
		group := v[0].Text
		stride := 0
		switch group {
		case "[avatar]":
			stride = 4
		case "[etc]":
			stride = 2
		default:
			return nil, fmt.Errorf("selection group %s unresolved", group)
		}
		if v[len(v)-1].Text != "[/"+group[1:] {
			return nil, fmt.Errorf("multiple selection subgroups")
		}
		v = v[1 : len(v)-1]
		if len(v) == 0 || len(v)%stride != 0 {
			return nil, fmt.Errorf("unresolved choice rows")
		}
		choice := BoxChoice{Category: byte(a.Value), Subcategory: byte(b.Value), Group: group}
		for n := 0; n < len(v); n += stride {
			row := make([]int32, stride)
			for j := range row {
				if v[n+j].Type != 0 {
					return nil, fmt.Errorf("noninteger choice row")
				}
				row[j] = v[n+j].Value
			}
			choice.Rows = append(choice.Rows, row)
		}
		out = append(out, choice)
		i = end
	}
	if len(out) == 0 {
		return nil, fmt.Errorf("missing selection categories")
	}
	return out, nil
}
