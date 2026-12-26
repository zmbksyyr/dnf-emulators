package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/gamewire"
	"fmt"
	"os"
)

func main() {
	g, e := catalog.LoadGameplay("../data/catalog/gameplay.json", "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07")
	if e != nil {
		panic(e)
	}
	var item uint32
	for _, m := range g.Monsters {
		if m.TutorialItem != 0 {
			item = m.TutorialItem
			fmt.Println("Tutorial item source:", m.ID, m.LastAction.Path, item)
		}
	}
	if item == 0 {
		panic("missing tutorial teaching item")
	}
	xp, e := g.MonsterXP(catalog.Monster{Level: 1})
	if e != nil {
		panic(e)
	}
	fmt.Println("Source normal level1 experience:", xp)
	p := gamewire.MonsterItemDrop(4097, 8192, 1, gamewire.EquipmentRecord(1, item, g.Items[item].Durability))
	os.WriteFile("../data/entry-check/required-drop.bin", p, 0644)
	fmt.Println("CN required-drop bytes:", len(p))
	os.WriteFile("../data/entry-check/experience.bin", gamewire.Experience(1, xp, 0), 0644)
}
