package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"os"
	"sort"
	"strings"
)

func part(c []pvf.Token, tag string) []pvf.Token {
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
	a, e := pvf.LoadArchive(pvf.Options{Path: "../data/Script.inner.pvf", MaxBytes: 2 * 1024 * 1024 * 1024})
	if e != nil {
		panic(e)
	}
	retained := map[uint32]catalog.Script{}
	counts := map[string]int{}
	for _, index := range []string{"list/stackable.lst", "list/equipment.lst"} {
		raw, e := a.Tokens(index)
		if e != nil {
			panic(e)
		}
		ids, e := catalog.IndexedPaths(raw)
		if e != nil {
			panic(e)
		}
		ordered := make([]uint32, 0, len(ids))
		for id := range ids {
			ordered = append(ordered, id)
		}
		sort.Slice(ordered, func(i, j int) bool { return ordered[i] < ordered[j] })
		for _, id := range ordered {
			path := strings.ToLower(ids[id])
			if strings.Contains(path, "/avatar/") {
				continue
			}
			s, e := catalog.ReadScript(a, ids[id])
			if e != nil {
				counts["unreadable"]++
				continue
			}
			counts[index+" read"]++
			rate := part(s.Cells, "[creation rate]")
			if len(rate) != 1 || rate[0].Type != 0 || rate[0].Value <= 0 {
				continue
			}
			counts[index+" positive_rate"]++
			grade := part(s.Cells, "[grade]")
			if len(grade) != 1 || grade[0].Type != 0 || grade[0].Value < 1 || grade[0].Value > 23 {
				continue
			}
			retained[id] = s
			fmt.Printf("candidate=%d grade=%d rate=%d path=%s\n", id, grade[0].Value, rate[0].Value, path)
		}
		fmt.Println("scanned", index, counts)
	}
	b, e := json.Marshal(struct {
		Source  pvf.ArchiveSnapshot
		Scripts map[uint32]catalog.Script
		Counts  map[string]int
	}{a.Snapshot(), retained, counts})
	if e != nil {
		panic(e)
	}
	if e = os.WriteFile("../data/catalog/drop-candidates-audit.json", b, 0644); e != nil {
		panic(e)
	}
}
