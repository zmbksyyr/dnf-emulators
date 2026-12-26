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
	cells, e := a.Tokens("list/stackable.lst")
	if e != nil {
		panic(e)
	}
	index, e := catalog.IndexedPaths(cells)
	if e != nil {
		panic(e)
	}
	out := catalog.FatiguePotions{Source: a.Snapshot(), Items: map[uint32]catalog.FatiguePotion{}, Pending: map[uint32]string{}}
	for id, path := range index {
		s, e := catalog.ResolveScript(a, path)
		if e != nil {
			continue
		}
		found := false
		for _, c := range s.Cells {
			found = found || c.Text == "[add fatigue]"
		}
		if !found {
			continue
		}
		p, e := catalog.ParseFatiguePotion(id, s)
		if e != nil {
			out.Pending[id] = e.Error()
		} else {
			out.Items[id] = p
		}
	}
	b, e := json.MarshalIndent(out, "", "  ")
	if e != nil {
		panic(e)
	}
	if e = os.WriteFile("../data/catalog/fatigue-potions-v112.json", b, 0600); e != nil {
		panic(e)
	}
	fmt.Printf("source=%s total_scanned=%d supported=%d pending=%d\n", out.Source.Checksum, len(index), len(out.Items), len(out.Pending))
}
