package catalog

import (
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"os"
	"path"
	"strings"
)

type TutorialReward struct{ Stage, Item, Amount uint32 }

func (g *Gameplay) ImportTutorialRewards(a *pvf.Archive, d Dungeons) error {
	g.TutorialRewards = map[uint32]TutorialReward{}
	g.RoomRewards = map[uint32][]uint32{}
	rows := section(g.Rules["etc/(r)serverparameter.etc"].Cells, "[escalade tutorial reward]")
	if len(rows)%3 != 0 {
		return fmt.Errorf("invalid tutorial reward table")
	}
	index, e := a.Tokens("list/stackable.lst")
	if e != nil {
		return e
	}
	paths, e := IndexedPaths(index)
	if e != nil {
		return e
	}
	for i := 0; i < len(rows); i += 3 {
		for _, v := range rows[i : i+3] {
			if v.Type != 0 || v.Value < 1 {
				return fmt.Errorf("invalid tutorial reward row")
			}
		}
		r := TutorialReward{uint32(rows[i].Value), uint32(rows[i+1].Value), uint32(rows[i+2].Value)}
		s, e := ReadScript(a, paths[r.Item])
		if e != nil {
			return e
		}
		kind, limit := section(s.Cells, "[stackable type]"), section(s.Cells, "[stack limit]")
		if len(kind) < 1 || kind[0].Text != "[waste]" || len(limit) != 1 || limit[0].Value < 1 {
			return fmt.Errorf("unsupported tutorial consumable")
		}
		g.Items[r.Item] = Item{ID: r.Item, Source: s, Kind: kind[0].Text, Stackable: true, StackLimit: uint32(limit[0].Value)}
		g.TutorialRewards[r.Stage] = r
	}
	for _, dungeon := range d.Dungeons {
		for _, r := range dungeon.Rooms {
			act := section(r.Source.Cells, "[basic action]")
			if len(act) != 1 {
				continue
			}
			name := path.Join(path.Dir(strings.ReplaceAll(r.Source.Path, "\\", "/")), act[0].Text)
			s, e := ReadScript(a, name)
			if e != nil {
				return e
			}
			g.Rules[name] = s
			for i, t := range s.Cells {
				if t.Text == "[TUTORIAL ITEM]" && i+2 < len(s.Cells) && s.Cells[i+1].Text == "[INDEX]" && s.Cells[i+2].Type == 0 {
					stage := uint32(s.Cells[i+2].Value)
					if _, ok := g.TutorialRewards[stage]; ok {
						g.RoomRewards[r.ID] = append(g.RoomRewards[r.ID], stage)
					}
				}
			}
		}
	}
	return nil
}

// Extend room ownership to nested source passive-object actions, which drive
// the potion guide in several professions rather than the map's basic action.
func (g *Gameplay) ImportObjectTutorialRewards(file string) error {
	raw, e := os.ReadFile(file)
	if e != nil {
		return e
	}
	var data struct {
		Scripts map[string]Script   `json:"scripts"`
		Rooms   map[uint32][]string `json:"room_scripts"`
	}
	if e = json.Unmarshal(raw, &data); e != nil {
		return e
	}
	for room, paths := range data.Rooms {
		seen := map[uint32]bool{}
		for _, v := range g.RoomRewards[room] {
			seen[v] = true
		}
		for _, p := range paths {
			s, ok := data.Scripts[p]
			if !ok {
				continue
			}
			for i, t := range s.Cells {
				if t.Text == "[TUTORIAL ITEM]" && i+2 < len(s.Cells) && s.Cells[i+1].Text == "[INDEX]" && s.Cells[i+2].Type == 0 {
					stage := uint32(s.Cells[i+2].Value)
					if _, ok := g.TutorialRewards[stage]; ok && !seen[stage] {
						g.RoomRewards[room] = append(g.RoomRewards[room], stage)
						seen[stage] = true
						g.Rules[p] = s
					}
				}
			}
		}
	}
	return nil
}
