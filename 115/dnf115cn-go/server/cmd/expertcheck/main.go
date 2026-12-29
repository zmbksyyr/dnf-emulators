package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/gamewire"
	"encoding/json"
	"fmt"
	"os"
)

func main() {
	c, e := catalog.LoadExpertJobs("../data/catalog/expert-jobs-v121.json", "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07")
	if e != nil {
		panic(e)
	}
	out := map[string][]byte{}
	for k := range c.Jobs {
		s, e := c.Initial(k)
		if e != nil {
			panic(e)
		}
		b, e := gamewire.ExpertJobInfo(s)
		if e != nil {
			panic(e)
		}
		out[fmt.Sprint(k)] = b
	}
	b, e := gamewire.UserInfoBasic(10, "ca666", 11, 0, 20, 0)
	if e != nil {
		panic(e)
	}
	b, e = gamewire.WithExpertJob(b, catalog.ExpertInitial{Type: 4, Experience: 133})
	if e != nil {
		panic(e)
	}
	out["basic"] = b
	b, e = gamewire.ExpertQuestFinished(2712, 0, [2][]gamewire.Skill{{{ID: 192, Level: 1, Slot: 14}}, {{ID: 192, Level: 1, Slot: 14}}})
	if e != nil {
		panic(e)
	}
	out["finish"] = b
	out["result"] = gamewire.ClearRewardWithQuestExperience(14608, 0, 0, 21390, 155600)
	if e = json.NewEncoder(os.Stdout).Encode(out); e != nil {
		panic(e)
	}
}
