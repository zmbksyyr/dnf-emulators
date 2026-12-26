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
	t, e := a.Tokens("list/stackable.lst")
	check(e)
	st, e := catalog.IndexedPaths(t)
	check(e)
	t, e = a.Tokens("list/equipment.lst")
	check(e)
	eq, e := catalog.IndexedPaths(t)
	check(e)
	out := catalog.BoxRules{Source: a.Snapshot(), Boxes: map[uint32]catalog.ShopItem{}, Items: map[uint32]catalog.Item{}, Pending: map[uint32]string{}}
	resolve := func(id uint32) (catalog.Item, error) {
		if v, ok := out.Items[id]; ok {
			return v, nil
		}
		path, stack := st[id], true
		if path == "" {
			path, stack = eq[id], false
		}
		s, e := catalog.ResolveScript(a, path)
		if e != nil {
			return catalog.Item{}, e
		}
		return catalog.ProjectBoxItem(id, s, stack)
	}
	for id, path := range st {
		s, e := catalog.ResolveScript(a, path)
		if e != nil {
			continue
		}
		kind := ""
		for i, c := range s.Cells {
			if c.Text == "[stackable type]" && i+1 < len(s.Cells) {
				kind = s.Cells[i+1].Text
				break
			}
		}
		if kind != "[booster]" && kind != "[booster selection]" && kind != "[cera booster]" {
			continue
		}
		box, e := catalog.ParseWeightedBox(id, s)
		if e != nil {
			out.Pending[id] = e.Error()
			continue
		}
		own, e := catalog.ProjectBoxItem(id, s, true)
		if e != nil {
			out.Pending[id] = e.Error()
			continue
		}
		valid := true
		for _, reward := range box.Booster {
			v, e := resolve(reward.Template)
			if e != nil {
				out.Pending[id] = fmt.Sprintf("reward%d: %v", reward.Template, e)
				valid = false
				break
			}
			if !v.Stackable && reward.Count != 1 {
				out.Pending[id] = "multiple equipment copies not projected"
				valid = false
				break
			}
			out.Items[v.ID] = v
		}
		if !valid {
			continue
		}
		out.Boxes[id] = box
		out.Items[id] = own
	}
	b, e := json.Marshal(out)
	check(e)
	check(os.WriteFile("../data/catalog/boxes-v115.json", b, 0600))
	fmt.Printf("scanned=%d supported_weighted=%d dependencies=%d pending=%d bytes=%d\n", len(st), len(out.Boxes), len(out.Items), len(out.Pending), len(b))
}
