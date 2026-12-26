package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/pvf"
	"encoding/json"
	"flag"
	"fmt"
	"os"
)

func main() {
	onlyWorld := flag.Bool("world-only", false, "regenerate only world catalog, preserving quest and gameplay catalogs")
	output := flag.String("out", "../data/catalog/world.json", "world-only output path")
	flag.Parse()
	a, e := pvf.LoadArchive(pvf.Options{Path: "../data/Script.inner.pvf", MaxBytes: 2 * 1024 * 1024 * 1024})
	if e != nil {
		panic(e)
	}
	w, e := catalog.ImportWorld(a)
	if e != nil {
		panic(e)
	}
	if *onlyWorld {
		b, err := json.Marshal(w)
		if err != nil {
			panic(err)
		}
		if err = os.WriteFile(*output, b, 0644); err != nil {
			panic(err)
		}
		fmt.Printf("PVF towns=%d areas=%d\n", len(w.Towns), len(w.Areas))
		return
	}
	q, e := catalog.ImportQuests(a)
	if e != nil {
		panic(e)
	}
	g, e := catalog.LoadGameplay("../data/catalog/gameplay.json", a.Snapshot().Checksum)
	if e != nil {
		panic(e)
	}
	p, e := catalog.ReadScript(a, "n_quest/questparameter.etc")
	if e != nil {
		panic(e)
	}
	g.Rules[p.Path] = p
	if e = g.ImportQuestEquipment(a, q); e != nil {
		panic(e)
	}
	b, e := json.Marshal(g)
	if e != nil {
		panic(e)
	}
	if e = os.WriteFile("../data/catalog/gameplay.json", b, 0644); e != nil {
		panic(e)
	}
	for name, v := range map[string]any{"world": w, "quests": q} {
		b, e := json.Marshal(v)
		if e != nil {
			panic(e)
		}
		if e = os.WriteFile("../data/catalog/"+name+".json", b, 0644); e != nil {
			panic(e)
		}
	}
	fmt.Printf("PVF towns=%d areas=%d quests=%d\n", len(w.Towns), len(w.Areas), len(q.Quests))
}
