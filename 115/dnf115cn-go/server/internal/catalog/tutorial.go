package catalog

import (
	"dnflocal/internal/pvf"
	"fmt"
)

type Tutorial struct {
	Job        string
	Dungeon    uint32
	Town, Area uint32
	X, Y       uint16
	Intro      string
	IntroAfter bool
	FirstQuest uint32
}

func (c Starter) TutorialFor(job string, adv byte) (Tutorial, error) {
	var found *Tutorial
	for i := 0; i < len(c.TutorialScript.Cells); i++ {
		all := c.TutorialScript.Cells
		if all[i].Type != 3 || all[i].Text != "[tutorial flow]" {
			continue
		}
		start := i + 1
		for i++; i < len(all) && !(all[i].Type == 3 && all[i].Text == "[/tutorial flow]"); i++ {
		}
		if i == len(all) {
			return Tutorial{}, fmt.Errorf("unterminated source tutorial")
		}
		cells := all[start:i]
		if len(cells) == 0 || cells[0].Type != 6 || cells[0].Text != job {
			continue
		}
		if len(cells) > 1 && cells[1].Type == 0 && cells[1].Value != int32(adv) {
			continue
		}
		event := false
		for _, t := range cells {
			if t.Type == 3 && t.Text == "[only for evnet]" {
				event = true
			}
		}
		if event {
			continue
		}
		if found != nil {
			return Tutorial{}, fmt.Errorf("ambiguous normal tutorial for %s", job)
		}
		vals := func(tag string, n int, max int32) ([]uint32, error) {
			v := section(cells, tag)
			if len(v) != n {
				return nil, fmt.Errorf("invalid %s", tag)
			}
			out := make([]uint32, n)
			for j, t := range v {
				if t.Type != 0 || t.Value < 0 || t.Value > max {
					return nil, fmt.Errorf("invalid %s value", tag)
				}
				out[j] = uint32(t.Value)
			}
			return out, nil
		}
		d, e := vals("[dungeon index]", 1, 2147483647)
		if e != nil {
			return Tutorial{}, e
		}
		town, e := vals("[town]", 2, 65535)
		if e != nil {
			return Tutorial{}, e
		}
		xy, e := vals("[startPos]", 2, 65535)
		if e != nil {
			return Tutorial{}, e
		}
		after, e := vals("[after tutorial]", 1, 1)
		if e != nil {
			return Tutorial{}, e
		}
		intro := section(cells, "[intro path]")
		if len(intro) != 1 || intro[0].Type != 6 {
			return Tutorial{}, fmt.Errorf("missing source intro")
		}
		t := Tutorial{Job: job, Dungeon: d[0], Town: town[0], Area: town[1], X: uint16(xy[0]), Y: uint16(xy[1]), Intro: intro[0].Text, IntroAfter: after[0] == 1}
		q := section(cells, "[first quest]")
		if len(q) > 0 {
			v, e := vals("[first quest]", 1, 2147483647)
			if e != nil {
				return Tutorial{}, e
			}
			t.FirstQuest = v[0]
		}
		found = &t
	}
	if found == nil {
		if t, ok := c.LegacyTutorials[job]; ok && adv == 0 {
			return t, nil
		}
		return Tutorial{}, fmt.Errorf("no source tutorial for %s", job)
	}
	return *found, nil
}

// IndexedPaths retains full-width dungeon/map/item IDs from the source list.
func IndexedPaths(cells []pvf.Token) (map[uint32]string, error) {
	if len(cells)%2 != 0 {
		return nil, fmt.Errorf("odd index cells")
	}
	out := map[uint32]string{}
	for i := 0; i < len(cells); i += 2 {
		a, b := cells[i], cells[i+1]
		if a.Type != 0 || a.Value < 0 || b.Type != 6 {
			return nil, fmt.Errorf("invalid index pair")
		}
		out[uint32(a.Value)] = b.Text
	}
	return out, nil
}
