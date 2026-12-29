package main

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/quest"
	"dnflocal/internal/tutorial"
	"encoding/binary"
	"fmt"
	"os"
	"path/filepath"
)

func main() {
	const sum = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	c, e := catalog.LoadStarter("../data/catalog/starter.json", sum)
	if e != nil {
		panic(e)
	}
	g, e := catalog.LoadGameplay("../data/catalog/gameplay.json", sum)
	if e != nil {
		panic(e)
	}
	ds, e := catalog.LoadDungeons("../data/catalog/quest-dungeons.json", sum)
	if e != nil {
		panic(e)
	}
	qc, e := catalog.LoadQuests("../data/catalog/quests.json")
	if e != nil {
		panic(e)
	}
	tmp, e := os.MkdirTemp("", "dnf-story-check-")
	if e != nil {
		panic(e)
	}
	defer os.RemoveAll(tmp)
	s, e := characters.Open(filepath.Join(tmp, "story.sqlite"), characters.Policy{InitialFatigue: 156})
	if e != nil {
		panic(e)
	}
	defer s.Close()
	ctx := context.Background()
	if e = s.OpenGameplay(ctx); e != nil {
		panic(e)
	}
	if e = s.OpenQuests(ctx); e != nil {
		panic(e)
	}
	r, e := s.Create(ctx, "StoryTest", 16, make([]byte, 10))
	if e != nil {
		panic(e)
	}
	q := quest.Session{Catalog: &qc, Dungeons: &ds, Gameplay: &g, Starter: &c, Store: s, Role: r}
	if _, e = q.Handle(31, []byte{31, 0, 73, 12}); e != nil {
		panic(e)
	}
	var def catalog.Dungeon
	for _, d := range ds.Dungeons {
		if d.QuestID == 3145 {
			def = d
			break
		}
	}
	n, e := tutorial.NewQuestDungeon(def, uint16(r.ID))
	if e != nil {
		panic(e)
	}
	n.Store = s
	n.Gameplay = &g
	n.Role = r.ID
	n.Run = "story-check"
	n.OnClear = q.ClearMap
	selectBody := make([]byte, 32)
	binary.LittleEndian.PutUint32(selectBody, def.ID)
	selectBody[9], selectBody[10] = 255, 255
	if _, e = n.Handle(16, selectBody); e != nil {
		panic(e)
	}
	for index, room := range def.Rooms {
		if index > 0 {
			move := make([]byte, 128)
			move[0], move[1] = room.X, room.Y
			if _, e = n.Handle(45, move); e != nil {
				panic(e)
			}
		}
		if _, e = n.Handle(37, make([]byte, 16)); e != nil {
			panic(e)
		}
		if [2]byte{room.X, room.Y} == def.Boss {
			for _, m := range room.Monsters {
				if m.Rank == 3 {
					check := make([]byte, 48)
					binary.LittleEndian.PutUint16(check, uint16(r.ID))
					binary.LittleEndian.PutUint16(check[2:], uint16(4096+m.Row))
					if _, e = n.Handle(117, check); e != nil {
						panic(e)
					}
					break
				}
			}
		}
		for _, m := range room.Monsters {
			death := make([]byte, 96)
			binary.LittleEndian.PutUint32(death, 4096+m.Row)
			killer := uint16(r.ID)
			if m.Team == 0 {
				killer = 65535
			}
			binary.LittleEndian.PutUint16(death[4:], killer)
			if _, e = n.Handle(39, death); e != nil {
				panic(e)
			}
			before, _ := s.TotalExperience(ctx, r.ID)
			if _, e = n.Handle(39, death); e != nil {
				panic(e)
			}
			after, _ := s.TotalExperience(ctx, r.ID)
			if before != after {
				panic("duplicate kill awarded twice")
			}
		}
	}
	if !n.Completed {
		panic("boss completion did not settle")
	}
	if _, e = q.Handle(34, []byte{34, 0, 73, 12, 255, 255, 1, 0, 255, 255, 0, 0, 0, 0, 0, 0}); e != nil {
		panic(e)
	}
	states, e := s.Quests(ctx, r.ID, sum)
	if e != nil || len(states) != 1 || states[0].Status != "completed" {
		panic("quest not committed")
	}
	xp, _ := s.TotalExperience(ctx, r.ID)
	gold, _ := s.Gold(ctx, r.ID)
	fmt.Printf("Source story replay: quest3145 dungeon%d maze%d rooms=%d; death retry protected; quest reward persisted xp=%d gold=%d. Synthetic requests, client acceptance pending.\n", def.ID, def.MazeIndex, len(def.Rooms), xp, gold)
}
