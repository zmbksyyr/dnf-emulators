package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/pvf"
	"encoding/json"
	"flag"
	"fmt"
	"os"
	"path/filepath"
)

func main() {
	source := flag.String("pvf", "../data/Script.inner.pvf", "decoded current PVF")
	output := flag.String("out", "../data/catalog/starter.json", "retained source and projections")
	dungeonOutput := flag.String("dungeons", "", "also import source tutorial dungeons")
	job := flag.Int("job", -1, "limit tutorial import to an indexed profession")
	flag.Parse()
	a, e := pvf.LoadArchive(pvf.Options{Path: *source, MaxBytes: 2 * 1024 * 1024 * 1024})
	if e != nil {
		panic(e)
	}
	c, e := catalog.ImportStarter(a)
	if e != nil {
		panic(e)
	}
	b, e := json.MarshalIndent(c, "", "  ")
	if e != nil {
		panic(e)
	}
	if e = os.MkdirAll(filepath.Dir(*output), 0755); e != nil {
		panic(e)
	}
	if e = os.WriteFile(*output, b, 0644); e != nil {
		panic(e)
	}
	for _, p := range c.Professions {
		fmt.Printf("profession=%d job=%s skills=%d equipment_categories=%d\n", p.ID, p.Job, len(p.Skills), len(p.EquipmentColumns))
	}
	if *dungeonOutput != "" {
		d, e := catalog.ImportTutorialDungeons(a, c, *job)
		if e != nil {
			panic(e)
		}
		b, e := json.MarshalIndent(d, "", "  ")
		if e != nil {
			panic(e)
		}
		if e = os.WriteFile(*dungeonOutput, b, 0644); e != nil {
			panic(e)
		}
		fmt.Printf("Tutorial dungeons: %d\n", len(d.Dungeons))
	}
}
