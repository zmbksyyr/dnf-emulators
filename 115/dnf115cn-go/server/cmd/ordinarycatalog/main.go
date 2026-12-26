package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
)

func main() {
	a, e := pvf.LoadArchive(pvf.Options{Path: "../data/Script.inner.pvf", MaxBytes: 2 * 1024 * 1024 * 1024})
	if e != nil {
		panic(e)
	}
	d, e := catalog.LoadDungeons("../data/catalog/quest-dungeons.json", a.Snapshot().Checksum)
	if e != nil {
		panic(e)
	}
	ordinary, pending, e := catalog.ImportOrdinaryMazes(a, d)
	if e != nil {
		panic(e)
	}
	g, e := catalog.LoadGameplay("../data/catalog/gameplay.json", a.Snapshot().Checksum)
	if e != nil {
		panic(e)
	}
	merged := catalog.Dungeons{Source: d.Source}
	for _, v := range d.Dungeons {
		if v.QuestID != 0 {
			merged.Dungeons = append(merged.Dungeons, v)
		}
	}
	for _, v := range ordinary.Dungeons {
		more, err := catalog.ImportGameplay(a, catalog.Dungeons{Source: d.Source, Dungeons: []catalog.Dungeon{v}})
		if err != nil {
			pending = append(pending, fmt.Sprintf("ordinary %d resources: %v", v.ID, err))
			continue
		}
		for id, def := range more.Items {
			g.Items[id] = def
		}
		for id, def := range more.Monsters {
			g.Monsters[id] = def
		}
		merged.Dungeons = append(merged.Dungeons, v)
		fmt.Printf("ordinary dungeon=%d maze=%d rooms=%d basis=%d\n", v.ID, v.MazeIndex, len(v.Rooms), v.Basis)
	}
	out := "../data/catalog/ordinary-staged"
	if e = os.MkdirAll(out, 0755); e != nil {
		panic(e)
	}
	for name, value := range map[string]any{"quest-dungeons.json": merged, "gameplay.json": g, "pending.json": pending} {
		b, e := json.MarshalIndent(value, "", "  ")
		if e != nil {
			panic(e)
		}
		if e = os.WriteFile(filepath.Join(out, name), b, 0644); e != nil {
			panic(e)
		}
	}
	fmt.Printf("source mazes=%d pending=%d\n", len(merged.Dungeons), len(pending))
}
