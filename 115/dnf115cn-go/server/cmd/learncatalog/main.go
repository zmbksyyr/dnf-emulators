package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"os"
	"sort"
)

func main() {
	a, e := pvf.LoadArchive(pvf.Options{Path: "../data/Script.inner.pvf", MaxBytes: 2 * 1024 * 1024 * 1024})
	if e != nil {
		panic(e)
	}
	c, e := catalog.LoadStarter("../data/catalog/starter.json", a.Snapshot().Checksum)
	if e != nil {
		panic(e)
	}
	raw, e := a.Tokens("skill/skilllist.lst")
	if e != nil {
		panic(e)
	}
	lists, e := catalog.IndexedPaths(raw)
	if e != nil {
		panic(e)
	}
	for i := range c.Professions {
		p := &c.Professions[i]
		name, ok := lists[uint32(p.ID)]
		if !ok {
			panic("source skill index missing")
		}
		raw, e = a.Tokens("skill/" + name)
		if e != nil {
			panic(e)
		}
		paths, e := catalog.IndexedPaths(raw)
		if e != nil {
			panic(e)
		}
		ids := make([]uint32, 0, len(paths))
		for id := range paths {
			ids = append(ids, id)
		}
		sort.Slice(ids, func(i, j int) bool { return ids[i] < ids[j] })
		for _, id := range ids {
			if id == 0 || id > 65535 {
				continue
			}
			if _, ok := p.SkillDefinitions[uint16(id)]; ok {
				continue
			}
			s, e := catalog.ReadScript(a, "skill/"+paths[id])
			if e != nil {
				panic(e)
			}
			p.SkillDefinitions[uint16(id)] = s
		}
		fmt.Printf("profession=%d definitions=%d\n", p.ID, len(p.SkillDefinitions))
	}
	b, e := json.Marshal(c)
	if e != nil {
		panic(e)
	}
	if e = os.WriteFile("../data/catalog/starter-learning-staged.json", b, 0644); e != nil {
		panic(e)
	}
}
