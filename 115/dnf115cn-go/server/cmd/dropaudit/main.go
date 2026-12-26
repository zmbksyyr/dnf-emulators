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
	out := map[string]catalog.Script{}
	if len(os.Args) > 1 && os.Args[1] == "-indexes" {
		for _, f := range a.Files() {
			p := strings.ToLower(f.ArchivePath)
			if strings.HasPrefix(p, "etc/") && strings.Count(p, "/") <= 2 && (strings.Contains(p, "item") || strings.Contains(p, "equip") || strings.Contains(p, "reward")) {
				fmt.Println(p)
			}
		}
		return
	}
	for _, f := range a.Files() {
		p := strings.ToLower(f.ArchivePath)
		if strings.HasPrefix(p, "etc/") && (strings.Contains(p, "drop") || strings.Contains(p, "dictionary")) && strings.HasSuffix(p, ".etc") {
			fmt.Println(p)
		}
	}
	for _, p := range []string{"etc/itemdictionary/(r)baseitemdictionarytable.etc", "etc/itemdictionary/(r)itemdictionary.etc", "etc/itemdictionary/(r)dungeondropinfo.etc", "etc/itemdictionary/(r)independentdropinfo.etc"} {
		s, e := catalog.ReadScript(a, p)
		if e != nil {
			fmt.Println(e)
			continue
		}
		out[p] = s
		fmt.Printf("SOURCE %s cells=%d first=%+v\n", p, len(s.Cells), s.Cells[:min(len(s.Cells), 20)])
	}
	raw, e := a.Tokens("list/equipment.lst")
	if e != nil {
		panic(e)
	}
	ids, e := catalog.IndexedPaths(raw)
	if e != nil {
		panic(e)
	}
	// Read a bounded sample of real low-ID equipment; this is diagnostic,
	// never a reward pool or runtime template fallback.
	count := 0
	for id, p := range ids {
		if id > 100000 {
			continue
		}
		s, e := catalog.ReadScript(a, p)
		if e != nil {
			continue
		}
		for i, t := range s.Cells {
			if t.Text == "[creation rate]" || t.Text == "[grade]" {
				fmt.Printf("EQU %d %s %s %+v\n", id, p, t.Text, s.Cells[i+1])
			}
		}
		count++
		if count >= 15 {
			break
		}
	}
	b, e := json.Marshal(out)
	if e != nil {
		panic(e)
	}
	if e = os.WriteFile("../data/catalog/drop-source-audit.json", b, 0644); e != nil {
		panic(e)
	}
}
