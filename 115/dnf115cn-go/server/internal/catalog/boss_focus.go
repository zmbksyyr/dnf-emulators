package catalog

import "sort"

// Some tutorial finals label their primary enemy [normal]. The final's
// cinematic nevertheless singles that actor out with ZOOM. Retain that
// source cue separately from Rank; never change HP/rank/drop multipliers.
func ApplyTutorialBossFocus(d *Dungeons, scenes map[uint32]Script) {
	for di := range d.Dungeons {
		for ri := range d.Dungeons[di].Rooms {
			r := &d.Dungeons[di].Rooms[ri]
			if [2]byte{r.X, r.Y} != d.Dungeons[di].Boss {
				continue
			}
			ranked := false
			for _, m := range r.Monsters {
				ranked = ranked || m.Rank == 3
			}
			for _, a := range r.AICharacters {
				ranked = ranked || a.Rank == 3
			}
			if ranked {
				continue
			}
			candidates := map[uint32]string{}
			var terminalRows []uint32
			terminalSource := ""
			for _, s := range scenes {
				mapID := section(s.Cells, "[MAP]")
				if len(mapID) != 1 || uint32(mapID[0].Value) != r.ID {
					continue
				}
				if rows := terminalDestroyedMonsters(s, *r); len(rows) > 0 && terminalSource == "" {
					terminalRows = rows
					terminalSource = s.Path
				}
				for i, t := range s.Cells {
					if t.Text != "[ZOOM]" {
						continue
					}
					end := i + 1
					for end < len(s.Cells) && s.Cells[end].Text != "[/ZOOM]" {
						end++
					}
					for j := i + 1; j+3 < end; j++ {
						if s.Cells[j].Text == "[TYPE]" && s.Cells[j+1].Text == "[MONSTER]" && s.Cells[j+2].Text == "[INDEX]" && s.Cells[j+3].Type == 0 {
							n := s.Cells[j+3].Value
							if n >= 0 && int(n) < len(r.Monsters) && r.Monsters[n].Team != 0 {
								candidates[uint32(n)] = s.Path
							}
						}
					}
				}
			}
			if len(candidates) == 1 {
				for row, source := range candidates {
					r.BossFocusRows = []uint32{row}
					r.BossFocusSource = source
				}
			} else if len(terminalRows) > 0 {
				r.ScriptClearRows = terminalRows
				r.ScriptClearSource = terminalSource
			}
		}
	}
}

// A final scene explicitly removes these exact source actors. This is a
// scripted end condition, distinct from requiring all combat minions dead.
func terminalDestroyedMonsters(s Script, r Room) []uint32 {
	start := -1
	for i, t := range s.Cells {
		if t.Text == "[SCENE]" {
			start = i
		}
	}
	if start < 0 {
		return nil
	}
	seen := map[uint32]bool{}
	for i := start; i < len(s.Cells); i++ {
		if s.Cells[i].Text != "[ACTOR]" {
			continue
		}
		end := i + 1
		for end < len(s.Cells) && s.Cells[end].Text != "[/ACTOR]" {
			end++
		}
		if end+1 >= len(s.Cells) || s.Cells[end+1].Text != "[DESTROY]" {
			i = end
			continue
		}
		index := section(s.Cells[i+1:end], "[INDEX]")
		monster := i+2 < end && s.Cells[i+1].Text == "[TYPE]" && s.Cells[i+2].Text == "[MONSTER]"
		if monster && len(index) == 1 && index[0].Type == 0 {
			n := index[0].Value
			if n >= 0 && int(n) < len(r.Monsters) {
				identity := section(s.Cells[i+1:end], "[OBJECT INDEX]")
				if len(identity) == 0 || len(identity) == 1 && identity[0].Type == 0 && uint32(identity[0].Value) == r.Monsters[n].Template {
					seen[uint32(n)] = true
				}
			}
		}
		i = end
	}
	var rows []uint32
	for row := range seen {
		rows = append(rows, row)
	}
	sort.Slice(rows, func(i, j int) bool { return rows[i] < rows[j] })
	return rows
}
