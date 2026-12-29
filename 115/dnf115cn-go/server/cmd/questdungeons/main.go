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
	q, e := catalog.LoadQuests("../data/catalog/quests.json")
	if e != nil {
		panic(e)
	}
	d, pending, e := catalog.ImportQuestDungeons(a, q, 20)
	if e != nil {
		panic(e)
	}
	b, e := json.Marshal(d)
	if e != nil {
		panic(e)
	}
	if e = os.WriteFile("../data/catalog/quest-dungeons.json", b, 0644); e != nil {
		panic(e)
	}
	b, _ = json.MarshalIndent(pending, "", "  ")
	os.WriteFile("../data/catalog/quest-dungeons-pending.json", b, 0644)
	fmt.Printf("Initial level <=20 quest mazes=%d unresolved=%d\n", len(d.Dungeons), len(pending))
	for _, v := range pending {
		fmt.Println(v)
	}
	g, e := catalog.LoadGameplay("../data/catalog/gameplay.json", a.Snapshot().Checksum)
	if e != nil {
		panic(e)
	}
	kept := catalog.Dungeons{Source: d.Source}
	for _, one := range d.Dungeons {
		additional, err := catalog.ImportGameplay(a, catalog.Dungeons{Source: d.Source, Dungeons: []catalog.Dungeon{one}})
		if err != nil {
			pending = append(pending, fmt.Sprintf("quest %d monster/item source: %v", one.QuestID, err))
			continue
		}
		kept.Dungeons = append(kept.Dungeons, one)
		for k, v := range additional.Monsters {
			g.Monsters[k] = v
		}
		for k, v := range additional.Items {
			g.Items[k] = v
		}
	}
	b, _ = json.Marshal(kept)
	os.WriteFile("../data/catalog/quest-dungeons.json", b, 0644)
	b, _ = json.MarshalIndent(pending, "", "  ")
	os.WriteFile("../data/catalog/quest-dungeons-pending.json", b, 0644)
	fmt.Printf("Playable source mazes=%d pending=%d\n", len(kept.Dungeons), len(pending))
	b, e = json.Marshal(g)
	if e != nil {
		panic(e)
	}
	if e = os.WriteFile("../data/catalog/gameplay.json", b, 0644); e != nil {
		panic(e)
	}
	fmt.Printf("Merged source monsters=%d items=%d\n", len(g.Monsters), len(g.Items))
}
