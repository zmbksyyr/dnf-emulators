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
	d, e := catalog.LoadDungeons("../data/catalog/tutorial-dungeons.json", a.Snapshot().Checksum)
	if e != nil {
		panic(e)
	}
	g, e := catalog.ImportGameplay(a, d)
	if e != nil {
		panic(e)
	}
	c, e := catalog.LoadStarter("../data/catalog/starter.json", a.Snapshot().Checksum)
	if e != nil {
		panic(e)
	}
	if e = g.ImportInitialEquipment(a, c); e != nil {
		panic(e)
	}
	b, e := json.MarshalIndent(g, "", "  ")
	if e != nil {
		panic(e)
	}
	if e = os.WriteFile("../data/catalog/gameplay.json", b, 0644); e != nil {
		panic(e)
	}
	fmt.Printf("Source monsters %d, direct equipment definitions %d, level thresholds %d\n", len(g.Monsters), len(g.Items), len(g.ExperienceThresholds))
}
