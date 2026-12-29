package catalog

import (
	"dnflocal/internal/pvf"
	"fmt"
)

// Import source quest-connected mazes. No random ordinary-maze selection or
// invented substitute map is used for a story objective.
func ImportQuestDungeons(a *pvf.Archive, q QuestCatalog, maxLevel uint32) (Dungeons, []string, error) {
	out := Dungeons{Source: a.Snapshot()}
	var pending []string
	raw, e := a.Tokens("list/dungeon.lst")
	if e != nil {
		return out, nil, e
	}
	dpaths, e := IndexedPaths(raw)
	if e != nil {
		return out, nil, e
	}
	raw, e = a.Tokens("list/map.lst")
	if e != nil {
		return out, nil, e
	}
	maps, e := IndexedPaths(raw)
	if e != nil {
		return out, nil, e
	}
	seen := map[uint32]bool{}
	for _, quest := range q.Quests {
		grade := section(quest.Script.Cells, "[grade]")
		if quest.MinimumLevel > maxLevel || quest.Kind != "[clear map]" || len(grade) != 1 || grade[0].Text != "[epic]" {
			continue
		}
		info := section(quest.Script.Cells, "[dungeon info]")
		if len(info) < 2 || info[0].Type != 0 || info[0].Value <= 0 {
			continue
		}
		id := uint32(info[0].Value)
		if seen[id] {
			continue
		}
		seen[id] = true
		source, e := ResolveScript(a, dpaths[id])
		if e != nil {
			pending = append(pending, e.Error())
			continue
		}
		level := section(source.Cells, "[minimum required level]")
		if len(level) != 1 || level[0].Type != 0 || level[0].Value < 0 {
			pending = append(pending, fmt.Sprintf("dungeon %d minimum level unresolved", id))
			continue
		}
		index := 0
		prefix := -1
		for i := 0; i < len(source.Cells); i++ {
			if source.Cells[i].Text != "[maze info]" || source.Cells[i].Type != 3 {
				continue
			}
			if prefix < 0 {
				prefix = i
			}
			start := i
			for i++; i < len(source.Cells) && !(source.Cells[i].Type == 3 && source.Cells[i].Text == "[maze info]"); i++ {
			}
			block := source.Cells[start:i]
			i--
			conn := section(block, "[quest connection]")
			maze := index
			index++
			if len(conn) != 3 || conn[0].Type != 0 || conn[0].Value != 0 || conn[1].Type != 0 || conn[1].Value <= 0 || conn[1].Value >= 40000 || conn[2].Value != -1 {
				continue
			}
			qid := uint16(conn[1].Value)
			qd, ok := q.Quests[uint32(qid)]
			if !ok || qd.MinimumLevel > maxLevel {
				continue
			}
			projected := source
			projected.Cells = append(append([]pvf.Token(nil), source.Cells[:prefix]...), block...)
			d, e := projectMaze(id, projected, false)
			if e != nil {
				pending = append(pending, e.Error())
				continue
			}
			d.Source = source
			d.QuestID = qid
			d.MazeIndex = byte(maze)
			d.MinimumLevel = uint32(level[0].Value)
			complete := true
			for j := range d.Rooms {
				r := &d.Rooms[j]
				r.Source, e = ResolveScript(a, maps[r.ID])
				if e == nil {
					r.Monsters, e = projectMonsters(r.Source, d.Basis)
				}
				if e != nil {
					pending = append(pending, fmt.Sprintf("dungeon %d quest %d map %d: %v", id, qid, r.ID, e))
					complete = false
					break
				}
			}
			if complete {
				out.Dungeons = append(out.Dungeons, d)
			}
		}
	}
	return out, pending, nil
}
