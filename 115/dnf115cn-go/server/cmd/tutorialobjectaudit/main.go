package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"os"
	"path"
	"strings"
)

func main() {
	a, e := pvf.LoadArchive(pvf.Options{Path: "../data/Script.inner.pvf", MaxBytes: 2 * 1024 * 1024 * 1024})
	if e != nil {
		panic(e)
	}
	raw, e := a.Tokens("list/passiveobject.lst")
	if e != nil {
		panic(e)
	}
	index, e := catalog.IndexedPaths(raw)
	if e != nil {
		panic(e)
	}
	d, e := catalog.LoadDungeons("../data/catalog/tutorial-dungeons.json", a.Snapshot().Checksum)
	if e != nil {
		panic(e)
	}
	scripts := map[string]catalog.Script{}
	roomScripts := map[uint32][]string{}
	var visit func(string, map[string]bool)
	visit = func(p string, seen map[string]bool) {
		p = strings.ToLower(strings.ReplaceAll(p, "\\", "/"))
		if seen[p] {
			return
		}
		seen[p] = true
		s, ok := scripts[p]
		if !ok {
			s, e = catalog.ReadScript(a, p)
			if e != nil {
				fmt.Println("MISSING", p)
				return
			}
			scripts[p] = s
		}
		for _, t := range s.Cells {
			if t.Type != 6 {
				continue
			}
			v := strings.ReplaceAll(t.Text, "\\", "/")
			ext := strings.ToLower(path.Ext(v))
			if ext != ".act" && ext != ".obj" {
				continue
			}
			q := path.Join(path.Dir(p), v)
			if _, ok := a.FindFile(q); ok {
				visit(q, seen)
			} else if _, ok = a.FindFile(v); ok {
				visit(v, seen)
			}
		}
	}
	for _, dg := range d.Dungeons {
		for _, r := range dg.Rooms {
			seen := map[string]bool{}
			c := r.Source.Cells
			for i, t := range c {
				if t.Text != "[passive object]" {
					continue
				}
				for j := i + 1; j+3 < len(c) && c[j].Type != 3; j += 4 {
					if c[j].Type == 0 {
						if p, ok := index[uint32(c[j].Value)]; ok {
							visit(p, seen)
						}
					}
				}
			}
			for p := range seen {
				roomScripts[r.ID] = append(roomScripts[r.ID], p)
			}
		}
	}
	b, e := json.MarshalIndent(map[string]any{"scripts": scripts, "room_scripts": roomScripts}, "", "  ")
	if e != nil {
		panic(e)
	}
	if e = os.WriteFile("../data/catalog/tutorial-object-scripts.json", b, 0644); e != nil {
		panic(e)
	}
	fmt.Println("Source object scripts", len(scripts))
}
