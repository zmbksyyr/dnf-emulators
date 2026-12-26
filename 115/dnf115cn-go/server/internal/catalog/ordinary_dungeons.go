package catalog

import (
	"dnflocal/internal/pvf"
	"fmt"
	"sort"
)

// Project ordinary, fixed-map mazes beside the already imported story mazes.
// Unsupported conditional/random shapes stay explicit pending entries.
func ImportOrdinaryMazes(a *pvf.Archive, known Dungeons) (Dungeons, []string, error) {
	out := Dungeons{Source: a.Snapshot()}
	var pending []string
	raw, e := a.Tokens("list/map.lst")
	if e != nil {
		return out, pending, e
	}
	maps, e := IndexedPaths(raw)
	if e != nil {
		return out, pending, e
	}
	unique := map[uint32]Script{}
	for _, d := range known.Dungeons {
		unique[d.ID] = d.Source
	}
	ids := make([]uint32, 0, len(unique))
	for id := range unique {
		ids = append(ids, id)
	}
	sort.Slice(ids, func(i, j int) bool { return ids[i] < ids[j] })
	allowed := map[string]bool{"[maze info]": true, "[size]": true, "[greed]": true, "[map specification]": true, "[/map specification]": true, "[start map]": true, "[/start map]": true, "[boss map]": true, "[/boss map]": true}
	for _, id := range ids {
		source, e := ResolveScript(a, unique[id].Path)
		if e != nil {
			return out, pending, e
		}
		if source.SHA256 != unique[id].SHA256 {
			return out, pending, fmt.Errorf("source dungeon changed during ordinary import")
		}
		minimum := section(source.Cells, "[minimum required level]")
		if len(minimum) != 1 || minimum[0].Type != 0 || minimum[0].Value < 0 {
			return out, pending, fmt.Errorf("ordinary dungeon minimum level absent")
		}
		var starts []int
		for i, t := range source.Cells {
			if t.Text == "[maze info]" {
				starts = append(starts, i)
			}
		}
		for maze, begin := range starts {
			end := len(source.Cells)
			if maze+1 < len(starts) {
				end = starts[maze+1]
			}
			block := source.Cells[begin:end]
			if len(section(block, "[quest connection]")) != 0 {
				continue
			}
			supported := true
			for _, t := range block {
				if t.Type == 3 && !allowed[t.Text] {
					supported = false
					break
				}
			}
			if !supported || maze > 255 {
				pending = append(pending, fmt.Sprintf("ordinary dungeon %d maze %d has unprojected rules", id, maze))
				continue
			}
			projected := source
			projected.Cells = append(append([]pvf.Token(nil), source.Cells[:starts[0]]...), block...)
			d, e := projectMaze(id, projected, false)
			if e != nil {
				pending = append(pending, e.Error())
				continue
			}
			d.Source = source
			d.MazeIndex = byte(maze)
			d.MinimumLevel = uint32(minimum[0].Value)
			for j := range d.Rooms {
				r := &d.Rooms[j]
				r.Source, e = ResolveScript(a, maps[r.ID])
				if e == nil {
					r.Monsters, e = projectMonsters(r.Source, d.Basis)
				}
				if e != nil {
					supported = false
					pending = append(pending, fmt.Sprintf("ordinary dungeon %d room %d: %v", id, r.ID, e))
					break
				}
			}
			if supported {
				out.Dungeons = append(out.Dungeons, d)
			}
		}
	}
	if e = ImportAICharacters(a, &out); e != nil {
		return out, pending, e
	}
	return out, pending, nil
}
