package catalog

import (
	"dfolan/internal/catalog/pvf"
	"fmt"
)

// DungeonEntryCost comes from the selected DGN, not a parallel dungeon table.
type DungeonEntryCost struct {
	Template uint32
	Count    uint32
	Consume  bool
}

// DungeonEntryCosts reads the retained native script, including on cache hits.
// Current source uses [required item] triples (item, count, flag=1) and
// [required item with trans]/[cost]/[default] pairs. Discounts are retained in
// the source; absent an authenticated benefit, entry uses its default price.
func DungeonEntryCosts(d DungeonDefinition) ([]DungeonEntryCost, error) {
	var out []DungeonEntryCost
	cells := d.Script.Cells
	for i := 0; i < len(cells); i++ {
		c := cells[i]
		if c.Type != 3 {
			continue
		}
		switch c.Text {
		case "[required item]":
			end := i + 1
			for end < len(cells) && cells[end].Type != 3 {
				end++
			}
			values := cells[i+1 : end]
			if len(values) == 0 || len(values)%3 != 0 {
				return nil, fmt.Errorf("dungeon %d: invalid [required item]", d.ID)
			}
			for j := 0; j < len(values); j += 3 {
				a, b, f := values[j], values[j+1], values[j+2]
				if a.Type != 0 || a.Value <= 0 || b.Type != 0 || b.Value <= 0 || f.Type != 0 || f.Value != 1 {
					return nil, fmt.Errorf("dungeon %d: invalid required item tuple", d.ID)
				}
				out = append(out, DungeonEntryCost{uint32(a.Value), uint32(b.Value), f.Value == 1})
			}
			i = end - 1
		case "[required item with trans]":
			end := i + 1
			for end < len(cells) && cells[end].Text != "[/required item with trans]" {
				end++
			}
			if end == len(cells) {
				return nil, fmt.Errorf("dungeon %d: unclosed entry costs", d.ID)
			}
			costs, err := dungeonTransCosts(cells[i+1 : end])
			if err != nil {
				return nil, fmt.Errorf("dungeon %d: %w", d.ID, err)
			}
			out = append(out, costs...)
			i = end
		}
	}
	return out, nil
}

func dungeonTransCosts(cells []pvf.Token) ([]DungeonEntryCost, error) {
	var out []DungeonEntryCost
	for i := 0; i < len(cells); i++ {
		if cells[i].Type != 3 || cells[i].Text != "[cost]" {
			return nil, fmt.Errorf("unexpected entry cost section")
		}
		end := i + 1
		for end < len(cells) && cells[end].Text != "[/cost]" {
			end++
		}
		if end == len(cells) {
			return nil, fmt.Errorf("unclosed [cost]")
		}
		block := cells[i+1 : end]
		if len(block) < 3 || block[0].Type != 3 || block[0].Text != "[default]" || block[1].Type != 0 || block[1].Value <= 0 || block[2].Type != 0 || block[2].Value <= 0 {
			return nil, fmt.Errorf("invalid entry default cost")
		}
		if len(block) > 3 {
			extra := block[3:]
			if len(extra) < 2 || extra[0].Text != "[discount]" || extra[len(extra)-1].Text != "[/discount]" || (len(extra)-2)%2 != 0 {
				return nil, fmt.Errorf("unsupported entry cost modifier")
			}
			for j := 1; j < len(extra)-1; j += 2 {
				if extra[j].Type != 6 || extra[j+1].Type != 0 || extra[j+1].Value < 0 {
					return nil, fmt.Errorf("invalid entry discount")
				}
			}
		}
		out = append(out, DungeonEntryCost{uint32(block[1].Value), uint32(block[2].Value), true})
		i = end
	}
	if len(out) == 0 {
		return nil, fmt.Errorf("empty entry costs")
	}
	return out, nil
}
