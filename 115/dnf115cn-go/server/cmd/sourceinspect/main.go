package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/pvf"
	"encoding/json"
	"flag"
	"fmt"
	"os"
	"strconv"
	"strings"
)

func main() {
	query := flag.String("find", "", "list archive paths containing query")
	path := flag.String("path", "", "read exact archive text path")
	items := flag.String("items", "", "comma-separated exact item IDs, resolve through current PVF lists")
	listPath := flag.String("index", "", "source list for ids")
	ids := flag.String("ids", "", "comma-separated indexed source ids")
	refs := flag.String("string-keys", "", "comma-separated exact string keys; use with -index list/n_string.lst -ids")
	flag.Parse()
	a, e := pvf.LoadArchive(pvf.Options{Path: "../data/Script.inner.pvf", MaxBytes: 2 * 1024 * 1024 * 1024})
	if e != nil {
		panic(e)
	}
	if *items != "" {
		paths := map[uint32]string{}
		for _, list := range []string{"list/stackable.lst", "list/equipment.lst"} {
			tokens, err := a.Tokens(list)
			if err != nil {
				panic(err)
			}
			index, err := catalog.IndexedPaths(tokens)
			if err != nil {
				panic(err)
			}
			for id, p := range index {
				paths[id] = p
			}
		}
		for _, raw := range strings.Split(*items, ",") {
			id, err := strconv.ParseUint(raw, 10, 32)
			if err != nil {
				panic(err)
			}
			p, ok := paths[uint32(id)]
			if !ok {
				panic("item absent from PVF index: " + raw)
			}
			s, err := catalog.ResolveScript(a, p)
			if err != nil {
				panic(err)
			}
			fmt.Printf("ITEM %d SOURCE %s SHA256 %s\n", id, s.Path, s.SHA256)
			if err = json.NewEncoder(os.Stdout).Encode(s); err != nil {
				panic(err)
			}
		}
		return
	}
	if *listPath != "" {
		tokens, err := a.Tokens(*listPath)
		if err != nil {
			panic(err)
		}
		index, err := catalog.IndexedPaths(tokens)
		if err != nil {
			panic(err)
		}
		for _, v := range strings.Split(*ids, ",") {
			id, err := strconv.ParseUint(v, 10, 32)
			if err != nil {
				panic(err)
			}
			path, ok := index[uint32(id)]
			if !ok {
				panic("source id absent")
			}
			if *refs != "" {
				raw, err := a.ReadText(path)
				if err != nil {
					panic(err)
				}
				fmt.Printf("SOURCE %d %s\n", id, path)
				for _, line := range strings.Split(raw, "\n") {
					key, _, found := strings.Cut(line, ">")
					for _, wanted := range strings.Split(*refs, ",") {
						if found && key == wanted {
							fmt.Println(line)
						}
					}
				}
				continue
			}
			s, err := catalog.ResolveScript(a, path)
			if err != nil {
				panic(err)
			}
			fmt.Printf("SOURCE %d %s\n", id, s.Path)
			json.NewEncoder(os.Stdout).Encode(s)
		}
		return
	}
	if *path != "" {
		for _, p := range strings.Split(*path, ",") {
			b, e := a.ReadText(p)
			if e != nil {
				panic(e)
			}
			fmt.Printf("SOURCE %s\n%s\n", p, b)
		}
		return
	}
	if *query == "" {
		panic("exact path or nonempty query required")
	}
	enc := json.NewEncoder(os.Stdout)
	for _, f := range a.Files() {
		for _, q := range strings.Split(*query, ",") {
			if strings.Contains(strings.ToLower(f.ArchivePath), strings.ToLower(q)) {
				enc.Encode(f)
				break
			}
		}
	}
}
