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
	if e = g.ImportOrdinaryDropCandidates(a); e != nil {
		panic(e)
	}
	if e = g.ImportSmartDropCandidates(a); e != nil {
		panic(e)
	}
	s, e := catalog.ReadScript(a, "etc/itemdropinfo_clearreward.etc")
	if e != nil {
		panic(e)
	}
	g.Rules[s.Path] = s
	b, e := json.Marshal(g)
	if e != nil {
		panic(e)
	}
	if e = os.WriteFile("../data/catalog/gameplay-drops-staged.json", b, 0644); e != nil {
		panic(e)
	}
	if g.DropSources != nil {
		fmt.Printf("PVF drop candidates=%d smart-levels=%d item definitions=%d drop-sources monsters=%d independent-keys=%d world-keys=%d missing=%d\n",
			len(g.DropCandidates), len(g.SmartDropCandidates), len(g.Items),
			len(g.DropSources.Monsters), len(g.DropSources.Independent), len(g.DropSources.World), len(g.DropSources.MissingReferences))
	} else {
		fmt.Printf("PVF drop candidates=%d smart-levels=%d item definitions=%d drop-sources=nil\n", len(g.DropCandidates), len(g.SmartDropCandidates), len(g.Items))
	}
}
