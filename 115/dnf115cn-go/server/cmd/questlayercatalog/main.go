package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"os"
)

func main() {
	check := func(e error) {
		if e != nil {
			panic(e)
		}
	}
	a, e := pvf.LoadArchive(pvf.Options{Path: "../data/Script.inner.pvf", MaxBytes: 2 * 1024 * 1024 * 1024})
	check(e)
	hash := a.Snapshot().Checksum
	d, e := catalog.LoadDungeons("../data/catalog/quest-dungeons-v105.json", hash)
	check(e)
	q, e := catalog.LoadQuests("../data/catalog/quests.json")
	check(e)
	g, e := catalog.LoadGameplay("../data/catalog/gameplay-quest-v105.json", hash)
	check(e)
	// Import per maze so an unrelated unsupported high-level layer cannot block
	// the supported story chain; retain a precise pending list instead.
	var pending []string
	count := 0
	for i, one := range d.Dungeons {
		tmp := catalog.Dungeons{Source: d.Source, Dungeons: []catalog.Dungeon{one}}
		if e = catalog.ImportQuestLayers(a, &tmp, q); e != nil {
			pending = append(pending, e.Error())
			continue
		}
		next := tmp.Dungeons[0]
		flat := next
		flat.Rooms = nil
		for _, r := range next.Rooms {
			flat.Rooms = append(flat.Rooms, r.LayerRooms...)
		}
		if len(flat.Rooms) > 0 {
			extra, err := catalog.ImportGameplay(a, catalog.Dungeons{Source: d.Source, Dungeons: []catalog.Dungeon{flat}})
			if err != nil {
				pending = append(pending, fmt.Sprintf("quest %d: %v", one.QuestID, err))
				continue
			}
			for id, m := range extra.Monsters {
				g.Monsters[id] = m
			}
			for id, item := range extra.Items {
				g.Items[id] = item
			}
			count += len(flat.Rooms)
		}
		d.Dungeons[i] = next
	}
	for file, value := range map[string]any{"quest-dungeons-v113.json": d, "gameplay-quest-v113.json": g, "quest-layers-v113-pending.json": pending} {
		b, e := json.Marshal(value)
		check(e)
		check(os.WriteFile("../data/catalog/"+file, b, 0600))
	}
	fmt.Printf("layers=%d pending=%d\n", count, len(pending))
}
