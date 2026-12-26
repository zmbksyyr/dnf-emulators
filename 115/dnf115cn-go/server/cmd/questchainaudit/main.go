// questchainaudit uses a read-only SQLite connection. It never opens the
// gameplay Store or advances the user's quests to simulate completion.
package main

import (
	"database/sql"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/quest"
	"encoding/json"
	"flag"
	"fmt"
	_ "modernc.org/sqlite"
	"os"
	"path/filepath"
	"sort"
)

type row struct {
	ID                 uint32
	Kind, Path         string
	Level              uint32
	Prerequisites      []uint32
	ObjectiveSupported bool
	RewardError        string
	MazeCount          int
	NPC                uint32
	NPCAreas           []string
}

func main() {
	roleID := flag.Int64("role", 10, "audit role")
	flag.Parse()
	const hash = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	check := func(e error) {
		if e != nil {
			panic(e)
		}
	}
	c, e := catalog.LoadStarter("../data/catalog/starter.json", hash)
	check(e)
	g, e := catalog.LoadGameplay("../data/catalog/gameplay-quest-v105.json", hash)
	check(e)
	q, e := catalog.LoadQuests("../data/catalog/quests.json")
	check(e)
	w, e := catalog.LoadWorld("../data/catalog/world.json")
	check(e)
	d, e := catalog.LoadDungeons("../data/catalog/quest-dungeons-v105.json", hash)
	check(e)
	dbpath, e := filepath.Abs("../data/diagnostic-v64/characters.sqlite")
	check(e)
	db, e := sql.Open("sqlite", "file:"+filepath.ToSlash(dbpath)+"?mode=ro")
	check(e)
	defer db.Close()
	var role characters.Role
	check(db.QueryRow("SELECT id,name,profession,level,options FROM characters WHERE id=?", *roleID).Scan(&role.ID, &role.Name, &role.Profession, &role.Level, &role.Options))
	role.Growth = characters.CreationGrowth(role.Options)
	role.Mode = characters.CharacterMode(role.Options)
	rs, e := db.Query("SELECT quest_id,status,remaining FROM quests WHERE character_id=? ORDER BY quest_id", role.ID)
	check(e)
	var states []characters.QuestState
	for rs.Next() {
		var s characters.QuestState
		check(rs.Scan(&s.ID, &s.Status, &s.Remaining))
		states = append(states, s)
	}
	check(rs.Err())
	check(rs.Close())
	session := quest.Session{Starter: &c, Gameplay: &g, Catalog: &q, Role: role}
	available := session.Available(states)
	wanted := map[uint32]bool{}
	for _, s := range states {
		wanted[uint32(s.ID)] = true
	}
	for _, id := range available {
		wanted[id] = true
	}
	for changed := true; changed; {
		changed = false
		for id, v := range q.Quests {
			if wanted[id] || v.MinimumLevel > 90 {
				continue
			}
			for _, pre := range v.Prerequisites {
				if wanted[pre] {
					wanted[id] = true
					changed = true
					break
				}
			}
		}
	}
	var rows []row
	for id := range wanted {
		v := q.Quests[id]
		r := row{ID: id, Kind: v.Kind, Path: v.Script.Path, Level: v.MinimumLevel, Prerequisites: v.Prerequisites}
		r.ObjectiveSupported = quest.ObjectiveSupported(v)
		_, err := catalog.QuestRewards(g.Rules["n_quest/questparameter.etc"], v, byte(v.MinimumLevel), role.Profession, role.Growth, g)
		if err != nil {
			r.RewardError = err.Error()
		}
		for _, maze := range d.Dungeons {
			if uint32(maze.QuestID) == id {
				r.MazeCount++
			}
		}
		if v.Kind == "[meet npc]" && len(v.ObjectiveCells) == 1 {
			r.NPC = uint32(v.ObjectiveCells[0].Value)
			for key, a := range w.Areas {
				found := false
				for _, script := range append([]catalog.Script{a.Map}, a.ImportedScripts...) {
					for n, cell := range script.Cells {
						if cell.Type != 3 || cell.Text != "[NPC]" {
							continue
						}
						for k := n + 1; k+4 < len(script.Cells) && script.Cells[k].Type != 3; k += 5 {
							if script.Cells[k].Type == 0 && uint32(script.Cells[k].Value) == r.NPC {
								found = true
							}
						}
					}
				}
				if found {
					r.NPCAreas = append(r.NPCAreas, key)
				}
			}
			sort.Strings(r.NPCAreas)
		}
		rows = append(rows, r)
	}
	sort.Slice(rows, func(i, j int) bool { return rows[i].ID < rows[j].ID })
	report := map[string]any{"source": hash, "role": role, "states": states, "available": available, "chain": rows, "scope": "static prerequisite descendants through source level90; not gameplay acceptance"}
	b, e := json.MarshalIndent(report, "", "  ")
	check(e)
	check(os.WriteFile("../data/catalog/quest-chain-v105.json", b, 0644))
	unsupported, rewardMissing, mazeMissing := 0, 0, 0
	for _, r := range rows {
		if !r.ObjectiveSupported {
			unsupported++
		}
		if r.RewardError != "" {
			rewardMissing++
		}
		if r.Kind == "[clear map]" && r.MazeCount == 0 {
			mazeMissing++
		}
	}
	fmt.Printf("role=%d chain=%d unsupported_objectives=%d unresolved_rewards=%d absent_clear_mazes=%d\n", role.ID, len(rows), unsupported, rewardMissing, mazeMissing)
}
