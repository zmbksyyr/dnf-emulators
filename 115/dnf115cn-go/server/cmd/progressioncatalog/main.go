// progressioncatalog emits a reviewable PVF-derived branch, skill and quest
// audit through level90. It does not mark skills learned or quests accepted.
package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/pvf"
	"encoding/json"
	"os"
	"sort"
	"strings"
)

func cells(c []pvf.Token, tag string) []pvf.Token {
	for i, t := range c {
		if t.Type == 3 && strings.EqualFold(t.Text, tag) {
			j := i + 1
			for j < len(c) && c[j].Type != 3 {
				j++
			}
			return c[i+1 : j]
		}
	}
	return nil
}

type skillRow struct {
	ID               uint16 `json:"id"`
	Path, Hash, Kind string
	RequiredLevel    int32   `json:"required_level"`
	SkillClass       int32   `json:"skill_class"`
	GrowMaximum      []int32 `json:"growtype_maximum"`
}
type professionRow struct {
	ID              byte `json:"id"`
	Job, Path, Hash string
	Branches        []catalog.InitialBranch `json:"branches"`
	Skills          []skillRow              `json:"skills_to_90"`
}
type questRow struct {
	ID                uint32 `json:"id"`
	Path, Hash, Kind  string
	Minimum, Maximum  uint32
	Jobs              []string
	GrowTypes         []int32
	Prerequisites     []uint32
	Objective, Reward []pvf.Token
}

func main() {
	const source = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"
	c, err := catalog.LoadStarter("../data/catalog/starter.json", source)
	if err != nil {
		panic(err)
	}
	q, err := catalog.LoadQuests("../data/catalog/quests.json")
	if err != nil {
		panic(err)
	}
	out := struct {
		Source      string          `json:"source_sha256"`
		Professions []professionRow `json:"professions"`
		Quests      []questRow      `json:"quests_to_90"`
	}{Source: source}
	for _, p := range c.Professions {
		row := professionRow{ID: p.ID, Job: p.Job, Path: p.Source.Path, Hash: p.Source.SHA256, Branches: p.Branches}
		ids := make([]int, 0, len(p.SkillDefinitions))
		for id := range p.SkillDefinitions {
			ids = append(ids, int(id))
		}
		sort.Ints(ids)
		for _, rawID := range ids {
			s := p.SkillDefinitions[uint16(rawID)]
			required := int32(0)
			if v := cells(s.Cells, "[required level]"); len(v) == 1 && v[0].Type == 0 {
				required = v[0].Value
			}
			if required > 90 {
				continue
			}
			r := skillRow{ID: uint16(rawID), Path: s.Path, Hash: s.SHA256, RequiredLevel: required, SkillClass: -1}
			if v := cells(s.Cells, "[type]"); len(v) == 1 {
				r.Kind = v[0].Text
			}
			if v := cells(s.Cells, "[skill class]"); len(v) == 1 && v[0].Type == 0 {
				r.SkillClass = v[0].Value
			}
			for _, v := range cells(s.Cells, "[growtype maximum level]") {
				if v.Type == 0 {
					r.GrowMaximum = append(r.GrowMaximum, v.Value)
				}
			}
			row.Skills = append(row.Skills, r)
		}
		out.Professions = append(out.Professions, row)
	}
	ids := make([]int, 0, len(q.Quests))
	for id := range q.Quests {
		ids = append(ids, int(id))
	}
	sort.Ints(ids)
	for _, rawID := range ids {
		d := q.Quests[uint32(rawID)]
		if d.MinimumLevel > 90 {
			continue
		}
		r := questRow{ID: uint32(rawID), Path: d.Script.Path, Hash: d.Script.SHA256, Kind: d.Kind, Minimum: d.MinimumLevel, Maximum: d.MaximumLevel, Jobs: d.Jobs, Prerequisites: d.Prerequisites, Objective: d.ObjectiveCells, Reward: d.RewardCells}
		for _, v := range cells(d.Script.Cells, "[grow type]") {
			if v.Type == 0 {
				r.GrowTypes = append(r.GrowTypes, v.Value)
			}
		}
		out.Quests = append(out.Quests, r)
	}
	b, err := json.Marshal(out)
	if err != nil {
		panic(err)
	}
	if err = os.WriteFile("../data/catalog/progression-to-90-audit.json", b, 0644); err != nil {
		panic(err)
	}
}
