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
	d, e := catalog.LoadDungeons("../data/catalog/tutorial-dungeons.json", a.Snapshot().Checksum)
	if e != nil {
		panic(e)
	}
	if e = g.ImportTutorialRewards(a, d); e != nil {
		panic(e)
	}
	if e = g.ImportObjectTutorialRewards("../data/catalog/tutorial-object-scripts.json"); e != nil {
		panic(e)
	}
	b, e := json.Marshal(g)
	if e != nil {
		panic(e)
	}
	if e = os.WriteFile("../data/catalog/gameplay.json", b, 0644); e != nil {
		panic(e)
	}
	fmt.Printf("PVF tutorial rewards: %v; rooms: %v\n", g.TutorialRewards, g.RoomRewards)
}
