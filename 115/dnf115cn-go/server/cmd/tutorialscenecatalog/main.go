package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"os"
	"strings"
)

func main() {
	a, e := pvf.LoadArchive(pvf.Options{Path: "../data/Script.inner.pvf", MaxBytes: 2 * 1024 * 1024 * 1024})
	if e != nil {
		panic(e)
	}
	idx, e := a.Tokens("list/cinematic.lst")
	if e != nil {
		panic(e)
	}
	paths, e := catalog.IndexedPaths(idx)
	if e != nil {
		panic(e)
	}
	out := map[uint32]catalog.Script{}
	for id, p := range paths {
		if strings.Contains(strings.ToLower(strings.ReplaceAll(p, "\\", "/")), "cataclysm/newtutorial/") {
			s, e := catalog.ReadScript(a, p)
			if e != nil {
				panic(e)
			}
			out[id] = s
		}
	}
	b, e := json.MarshalIndent(out, "", "  ")
	if e != nil {
		panic(e)
	}
	if e = os.WriteFile("../data/catalog/tutorial-cinematics.json", b, 0644); e != nil {
		panic(e)
	}
	fmt.Println("Cinematic scripts", len(out))
}
