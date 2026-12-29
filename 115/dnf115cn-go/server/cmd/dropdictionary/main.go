// dropdictionary audits the current PVF's base item dictionary and level
// ranges. It emits source scripts and does not choose fallback items/weights.
package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"os"
	"sort"
)

type row struct {
	ID              uint32         `json:"id"`
	DictionaryGrade int32          `json:"dictionary_grade"`
	Script          catalog.Script `json:"script"`
}

func section(c []pvf.Token, tag string) []pvf.Token {
	for i, t := range c {
		if t.Type == 3 && t.Text == tag {
			j := i + 1
			for j < len(c) && c[j].Type != 3 {
				j++
			}
			return c[i+1 : j]
		}
	}
	return nil
}

func main() {
	a, err := pvf.LoadArchive(pvf.Options{Path: "../data/Script.inner.pvf", MaxBytes: 2 * 1024 * 1024 * 1024})
	if err != nil {
		panic(err)
	}
	base, err := catalog.ReadScript(a, "etc/itemdictionary/(r)baseitemdictionarytable.etc")
	if err != nil {
		panic(err)
	}
	ranges, err := catalog.ReadScript(a, "etc/itemdictionary/(r)dungeondropinfo.etc")
	if err != nil {
		panic(err)
	}
	values := section(base.Cells, "[base table]")
	if len(values)%2 != 0 {
		panic("base item dictionary pair shape")
	}
	index, err := a.Tokens("list/equipment.lst")
	if err != nil {
		panic(err)
	}
	paths, err := catalog.IndexedPaths(index)
	if err != nil {
		panic(err)
	}
	rows := make([]row, 0, len(values)/2)
	counts := map[string]int{}
	for i := 0; i < len(values); i += 2 {
		id, grade := values[i], values[i+1]
		if id.Type != 0 || grade.Type != 0 || id.Value <= 0 || grade.Value < 0 {
			panic("base item dictionary value")
		}
		path, ok := paths[uint32(id.Value)]
		if !ok {
			counts["path_missing"]++
			continue
		}
		s, e := catalog.ReadScript(a, path)
		if e != nil {
			counts["script_unreadable"]++
			continue
		}
		rows = append(rows, row{uint32(id.Value), grade.Value, s})
		counts["retained"]++
		if len(section(s.Cells, "[creation rate]")) == 1 {
			counts["explicit_creation_rate"]++
		} else {
			counts["implicit_creation_rate"]++
		}
	}
	sort.Slice(rows, func(i, j int) bool { return rows[i].ID < rows[j].ID })
	out := struct {
		Source pvf.ArchiveSnapshot `json:"source"`
		Base   catalog.Script      `json:"base"`
		Ranges catalog.Script      `json:"ranges"`
		Rows   []row               `json:"rows"`
		Counts map[string]int      `json:"counts"`
	}{a.Snapshot(), base, ranges, rows, counts}
	b, err := json.Marshal(out)
	if err != nil {
		panic(err)
	}
	if err = os.WriteFile("../data/catalog/drop-dictionary-audit.json", b, 0644); err != nil {
		panic(err)
	}
	fmt.Printf("dictionary rows=%d explicit=%d implicit=%d missing=%d\n", len(rows), counts["explicit_creation_rate"], counts["implicit_creation_rate"], counts["path_missing"])
}
