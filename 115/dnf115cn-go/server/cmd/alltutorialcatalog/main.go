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
	if len(os.Args) > 1 && os.Args[1] == "-project-existing" {
		p := "../data/catalog/all-tutorial-staged/tutorial-dungeons.json"
		d, e := catalog.LoadDungeons(p, "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07")
		if e != nil {
			panic(e)
		}
		raw, e := os.ReadFile("../data/catalog/tutorial-cinematics.json")
		if e != nil {
			panic(e)
		}
		var c map[uint32]catalog.Script
		if e = json.Unmarshal(raw, &c); e != nil {
			panic(e)
		}
		catalog.ApplyTutorialBossFocus(&d, c)
		for _, dg := range d.Dungeons {
			for _, r := range dg.Rooms {
				if len(r.BossFocusRows) > 0 {
					fmt.Printf("Boss focus map=%d rows=%v source=%s\n", r.ID, r.BossFocusRows, r.BossFocusSource)
				}
			}
		}
		raw, e = json.MarshalIndent(d, "", "  ")
		if e != nil {
			panic(e)
		}
		if e = os.WriteFile(p, raw, 0644); e != nil {
			panic(e)
		}
		return
	}
	a, e := pvf.LoadArchive(pvf.Options{Path: "../data/Script.inner.pvf", MaxBytes: 2 * 1024 * 1024 * 1024})
	if e != nil {
		panic(e)
	}
	out := "../data/catalog/all-tutorial-staged"
	if e = os.MkdirAll(out, 0755); e != nil {
		panic(e)
	}
	write := func(name string, v any) {
		b, e := json.MarshalIndent(v, "", "  ")
		if e != nil {
			panic(e)
		}
		if e = os.WriteFile(filepath.Join(out, name), b, 0644); e != nil {
			panic(e)
		}
	}
	for _, p := range []string{"dungeon/tutorial/tutorial_timegate.dgn", "dungeon/tutorial/tutorial_timegate2.dgn", "etc/tutorialinfo.etc", "etc/tutorial/tutorialtext.etc", "map/tutorial_timegate/61007(0,0)_start.map", "map/tutorial_timegate2/61014(0,0)_start.map", "map/tutorial_timegate/action/61013_6704.act", "map/tutorial_timegate2/action/61020_6705.act"} {
		s, e := catalog.ReadScript(a, p)
		if e != nil {
			panic(e)
		}
		write(filepath.Base(p)+".json", s)
	}
	for _, p := range []string{"cinematic/dungeon/cataclysm/newtutorial/creatormage/61020_6705.cmt", "cinematic/dungeon/cataclysm/newtutorial/demonicswordman/61013_6704.cmt"} {
		s, e := catalog.ReadScript(a, p)
		if e != nil {
			panic(e)
		}
		write(filepath.Base(p)+".json", s)
	}
	c, e := catalog.ImportStarter(a)
	if e != nil {
		panic(e)
	}
	d, e := catalog.LoadDungeons("../data/catalog/tutorial-all-staged.json", a.Snapshot().Checksum)
	if e != nil {
		panic(e)
	}
	if e = catalog.ImportLegacyTutorials(a, &c, &d); e != nil {
		panic(e)
	}
	if e = catalog.ImportAICharacters(a, &d); e != nil {
		panic(e)
	}
	cineRaw, e := os.ReadFile("../data/catalog/tutorial-cinematics.json")
	if e != nil {
		panic(e)
	}
	var scenes map[uint32]catalog.Script
	if e = json.Unmarshal(cineRaw, &scenes); e != nil {
		panic(e)
	}
	catalog.ApplyTutorialBossFocus(&d, scenes)
	write("starter.json", c)
	write("tutorial-dungeons.json", d)
	g, e := catalog.ImportGameplay(a, d)
	if e != nil {
		panic(e)
	}
	if e = g.ImportInitialEquipment(a, c); e != nil {
		panic(e)
	}
	if e = g.ImportTutorialRewards(a, d); e != nil {
		panic(e)
	}
	if e = g.ImportObjectTutorialRewards("../data/catalog/tutorial-object-scripts.json"); e != nil {
		panic(e)
	}
	// Keep the already imported ordinary quest/item coverage when widening
	// tutorials. Rebuilding a tutorial subset must not remove live catalog data.
	previous, e := catalog.LoadGameplay("../data/catalog/gameplay.json", a.Snapshot().Checksum)
	if e != nil {
		panic(e)
	}
	for id, v := range previous.Items {
		if _, ok := g.Items[id]; !ok {
			g.Items[id] = v
		}
	}
	for id, v := range previous.Monsters {
		if _, ok := g.Monsters[id]; !ok {
			g.Monsters[id] = v
		}
	}
	for id, v := range previous.Rules {
		if _, ok := g.Rules[id]; !ok {
			g.Rules[id] = v
		}
	}
	write("gameplay.json", g)
	fmt.Printf("Imported %d tutorial dungeons, %d monster definitions, %d items\n", len(d.Dungeons), len(g.Monsters), len(g.Items))
}
