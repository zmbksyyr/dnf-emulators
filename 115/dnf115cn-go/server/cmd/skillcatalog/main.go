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
	cells, e := a.Tokens("skill/archerskill.lst")
	if e != nil {
		panic(e)
	}
	ids, e := catalog.IndexedPaths(cells)
	if e != nil {
		panic(e)
	}
	all := map[uint32]catalog.Script{}
	for id, path := range ids {
		s, e := catalog.ReadScript(a, "skill/"+path)
		if e != nil {
			panic(e)
		}
		all[id] = s
		for i, t := range s.Cells {
			if t.Type == 3 && strings.EqualFold(t.Text, "[icon]") && i+2 < len(s.Cells) && s.Cells[i+2].Value == 156 {
				fmt.Printf("ICON156 id=%d path=%s icon=%s\n", id, path, s.Cells[i+1].Text)
			}
		}
	}
	b, e := json.MarshalIndent(all, "", "  ")
	if e != nil {
		panic(e)
	}
	if e = os.WriteFile("../data/catalog/archer-skill-definitions.json", b, 0644); e != nil {
		panic(e)
	}
	fmt.Printf("Read %d source skill definitions\n", len(all))
}
