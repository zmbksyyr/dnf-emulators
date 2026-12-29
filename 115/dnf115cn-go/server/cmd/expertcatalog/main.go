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
	index, e := catalog.ResolveScript(a, "list/expertjob.lst")
	check(e)
	paths, e := catalog.IndexedPaths(index.Cells)
	check(e)
	c := catalog.ExpertJobs{Source: a.Snapshot(), Index: index, Jobs: map[byte]catalog.Script{}}
	for id, path := range paths {
		if id < 1 || id > 4 {
			panic("unverified expert wire mode")
		}
		s, e := catalog.ResolveScript(a, path)
		check(e)
		c.Jobs[byte(id)] = s
	}
	for id := range c.Jobs {
		s, e := c.Initial(id)
		check(e)
		fmt.Printf("expert=%d level=%d endurance=%d recipes=%v\n", id, s.Level, s.Endurance, s.Recipes)
	}
	b, e := json.MarshalIndent(c, "", "  ")
	check(e)
	check(os.WriteFile("../data/catalog/expert-jobs-v121.json", b, 0600))
}
