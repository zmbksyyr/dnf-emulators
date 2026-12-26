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
	ability, e := catalog.ResolveScript(a, "skill/abilitydatas.dat")
	check(e)
	cases := catalog.AbilityCaseOptions(ability)
	out := catalog.AvatarBoxes{Source: a.Snapshot(), Boxes: map[uint32]catalog.AvatarBox{}, Items: map[uint32]catalog.AvatarChoiceItem{}, Pending: map[uint32]string{}}
	section := func(s catalog.Script, tag string) []pvf.Token {
		for i, c := range s.Cells {
			if c.Text == tag {
				end := i + 1
				for end < len(s.Cells) && s.Cells[end].Type != 3 {
					end++
				}
				return s.Cells[i+1 : end]
			}
		}
		return nil
	}
	for id, path := range st {
		s, e := catalog.ResolveScript(a, path)
		if e != nil {
			continue
		}
		kind := section(s, "[stackable type]")
		if len(kind) == 0 || kind[0].Text != "[booster selection]" {
			continue
		}
		choices, e := catalog.InspectBoxChoices(s)
		if e != nil {
			out.Pending[id] = e.Error()
			continue
		}
		valid := true
		for _, tag := range []string{"[expiration date]", "[usable period]", "[daily delete item]", "[need material]"} {
			if len(section(s, tag)) > 0 {
				valid = false
				out.Pending[id] = "unmodelled lifetime/material"
			}
		}
		mode := section(s, "[booster selection num]")
		if len(mode) != 1 || mode[0].Value != 0 {
			valid = false
			out.Pending[id] = "not whole-category selection"
		}
		for _, choice := range choices {
			if choice.Group != "[avatar]" || len(choice.Rows) > 32 {
				valid = false
				out.Pending[id] = "not bounded avatar category"
				break
			}
			for _, row := range choice.Rows {
				if len(row) != 4 || row[0] <= 0 || row[1] != 1 || row[2] != 3 || row[3] != 0 {
					valid = false
					out.Pending[id] = "unverified avatar grant flags"
					break
				}
				rid := uint32(row[0])
				if _, ok := out.Items[rid]; ok {
					continue
				}
				rs, e := catalog.ResolveScript(a, eq[rid])
				if e != nil {
					valid = false
					out.Pending[id] = e.Error()
					break
				}
				k := section(rs, "[equipment type]")
				if len(k) == 0 || !strings.Contains(k[0].Text, "avatar") {
					valid = false
					out.Pending[id] = "not avatar definition"
					break
				}
				options, e := catalog.AvatarOptions(rs, cases)
				if e != nil {
					valid = false
					out.Pending[id] = e.Error()
					break
				}
				out.Items[rid] = catalog.AvatarChoiceItem{Item: catalog.Item{ID: rid, Kind: k[0].Text, Source: rs}, Options: options}
			}
		}
		level := section(s, "[minimum level]")
		if len(level) != 1 || level[0].Value < 1 {
			valid = false
			out.Pending[id] = "missing level"
		}
		if valid {
			out.Boxes[id] = catalog.AvatarBox{Source: s, Categories: choices, MinimumLevel: uint32(level[0].Value)}
		}
	}
	needed := map[uint32]bool{}
	for _, box := range out.Boxes {
		for _, category := range box.Categories {
			for _, row := range category.Rows {
				needed[uint32(row[0])] = true
			}
		}
	}
	for id := range out.Items {
		if !needed[id] {
			delete(out.Items, id)
		}
	}
	b, e := json.Marshal(out)
	check(e)
	check(os.WriteFile("../data/catalog/avatar-boxes-v118.json", b, 0600))
	fmt.Printf("boxes=%d avatars=%d pending=%d ability_cases=%d\n", len(out.Boxes), len(out.Items), len(out.Pending), len(cases))
}
