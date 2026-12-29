package catalog

import (
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"os"
)

type AvatarBox struct {
	Source       Script
	Categories   []BoxChoice
	MinimumLevel uint32
}
type AvatarChoiceItem struct {
	Item    Item
	Options []uint16
}
type AvatarBoxes struct {
	Source  pvf.ArchiveSnapshot
	Boxes   map[uint32]AvatarBox
	Items   map[uint32]AvatarChoiceItem
	Pending map[uint32]string
}

func AbilityCaseOptions(s Script) map[uint32][]uint16 {
	out := map[uint32][]uint16{}
	for i := 0; i < len(s.Cells); i++ {
		if s.Cells[i].Text != "[ability case]" || i+1 >= len(s.Cells) {
			continue
		}
		end := i + 1
		for end < len(s.Cells) && s.Cells[end].Text != "[/ability case]" {
			end++
		}
		v := s.Cells[i+1 : end]
		if len(v) < 1 || v[0].Type != 0 {
			continue
		}
		var opts []uint16
		valid := true
		for j := 1; j < len(v); {
			if j+3 >= len(v) || v[j].Type != 0 || v[j].Value < 0 || v[j].Value > 255 || v[j+1].Type != 6 {
				valid = false
				break
			}
			width := 4
			if v[j+1].Text == "[SKILL_LEVEL]" {
				width = 5
			}
			if j+width > len(v) {
				valid = false
				break
			}
			opts = append(opts, uint16(v[j].Value))
			j += width
		}
		if valid {
			out[uint32(v[0].Value)] = opts
		}
		i = end
	}
	return out
}
func AvatarOptions(s Script, cases map[uint32][]uint16) ([]uint16, error) {
	if v := section(s.Cells, "[ability case index]"); len(v) == 1 && v[0].Type == 0 {
		if opts, ok := cases[uint32(v[0].Value)]; ok {
			return opts, nil
		}
		return nil, fmt.Errorf("unresolved ability case")
	}
	v := section(s.Cells, "[avatar select ability]")
	if len(v) == 0 {
		return []uint16{0}, nil
	}
	var out []uint16
	for i := 0; i < len(v); {
		if i+3 >= len(v) || v[i].Type != 0 || v[i].Value < 0 || v[i].Value > 255 || v[i+1].Type != 6 {
			return nil, fmt.Errorf("unresolved avatar option rows")
		}
		width := 4
		if v[i+1].Text == "[SKILL_LEVEL]" {
			width = 5
		}
		if i+width > len(v) {
			return nil, fmt.Errorf("truncated avatar option")
		}
		out = append(out, uint16(v[i].Value))
		i += width
	}
	return out, nil
}
func LoadAvatarBoxes(path, hash string) (AvatarBoxes, error) {
	var c AvatarBoxes
	b, e := os.ReadFile(path)
	if e != nil {
		return c, e
	}
	if e = json.Unmarshal(b, &c); e != nil {
		return c, e
	}
	if c.Source.Checksum != hash {
		return c, fmt.Errorf("avatar boxes PVF mismatch")
	}
	return c, nil
}
