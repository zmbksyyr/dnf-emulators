package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"os"
)

func main() {
	a, e := pvf.LoadArchive(pvf.Options{Path: "../data/Script.inner.pvf", MaxBytes: 2 * 1024 * 1024 * 1024})
	if e != nil {
		panic(e)
	}
	g, e := catalog.LoadGameplay("../data/catalog/gameplay.json", a.Snapshot().Checksum)
	if e != nil {
		panic(e)
	}
	q, e := catalog.LoadQuests("../data/catalog/quests.json")
	if e != nil {
		panic(e)
	}
	before := len(g.Items)
	pending, e := g.ImportQuestStackables(a, q)
	if e != nil {
		panic(e)
	}
	old, e := catalog.LoadDungeons("../data/catalog/quest-dungeons.json", g.Source.Checksum)
	if e != nil {
		panic(e)
	}
	more, mazePending, e := catalog.ImportQuestDungeons(a, q, 90)
	if e != nil {
		panic(e)
	}
	pending = append(pending, mazePending...)
	seen := map[string]bool{}
	for _, d := range old.Dungeons {
		seen[fmt.Sprintf("%d/%d", d.ID, d.MazeIndex)] = true
	}
	for _, d := range more.Dungeons {
		key := fmt.Sprintf("%d/%d", d.ID, d.MazeIndex)
		if seen[key] {
			continue
		}
		extra, e := catalog.ImportGameplay(a, catalog.Dungeons{Source: more.Source, Dungeons: []catalog.Dungeon{d}})
		if e != nil {
			pending = append(pending, fmt.Sprintf("quest %d monster source: %v", d.QuestID, e))
			continue
		}
		old.Dungeons = append(old.Dungeons, d)
		seen[key] = true
		for id, m := range extra.Monsters {
			if _, ok := g.Monsters[id]; !ok {
				g.Monsters[id] = m
			}
		}
		for id, item := range extra.Items {
			if _, ok := g.Items[id]; !ok {
				g.Items[id] = item
			}
		}
	}
	for name, value := range map[string]any{"gameplay-quest-v105.json": g, "quest-dungeons-v105.json": old, "quest-v105-pending.json": pending} {
		b, e := json.Marshal(value)
		if e != nil {
			panic(e)
		}
		if e = os.WriteFile("../data/catalog/"+name, b, 0644); e != nil {
			panic(e)
		}
	}
	fmt.Printf("items before=%d after=%d pending=%d source=%s\n", before, len(g.Items), len(pending), g.Source.Checksum)
}
