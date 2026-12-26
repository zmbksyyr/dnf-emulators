package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
)

func main() {
	c, e := catalog.LoadStarter("../data/catalog/starter.json", "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07")
	if e != nil {
		panic(e)
	}
	p, e := c.Profession(16)
	if e != nil {
		panic(e)
	}
	stats, e := gamewire.PackedStats(p.Attributes)
	if e != nil {
		panic(e)
	}
	var trees [2][]gamewire.Skill
	for t := range trees {
		for i, s := range p.Skills {
			trees[t] = append(trees[t], gamewire.Skill{ID: s.ID, Level: s.Level, Slot: uint16(i + 14)})
		}
	}
	basic, e := gamewire.UserInfoBasic(1, "LocalTest01", 16, 1, 1, characters.CharacterModeOrdinary)
	if e != nil {
		panic(e)
	}
	// The same empty-equipment envelope with the odyssey mode byte, so the
	// retained native cursor can be replayed against both answers.
	basicOdyssey, e := gamewire.UserInfoBasic(1, "LocalTest01", 16, 1, 1, characters.CharacterModeOdyssey)
	if e != nil {
		panic(e)
	}
	addition, e := gamewire.UserInfoAddition(1, stats, trees)
	if e != nil {
		panic(e)
	}
	// 带"已穿时装"的同一份正文:装备段从 15 字节变成 `1 + n×142 + 14`。
	// 三个号都是本机 PVF 里真买得到的时装(上衣 / 皮肤 / 武器装扮),部位号与客户端
	// 自己在 CMD19 里用的空间 3 格号一致。
	worn, e := gamewire.UserInfoAdditionWithWorn(1, stats, trees, []gamewire.WornAvatar{
		{Part: 3, Template: 412500081},
		{Part: 8, Template: 412580072},
		{Part: 10, Template: 412600242},
	})
	if e != nil {
		panic(e)
	}
	skills, e := gamewire.SkillInfo(1, trees)
	if e != nil {
		panic(e)
	}
	out := "../data/entry-check"
	if e = os.MkdirAll(out, 0755); e != nil {
		panic(e)
	}
	for name, b := range map[string][]byte{"basic.bin": basic, "basic-odyssey.bin": basicOdyssey, "addition.bin": addition, "addition-worn.bin": worn, "skills.bin": skills, "stats.bin": stats} {
		if e = os.WriteFile(filepath.Join(out, name), b, 0644); e != nil {
			panic(e)
		}
		fmt.Printf("%s %d bytes\n", name, len(b))
	}
	raw, _ := json.MarshalIndent(p.Skills, "", "  ")
	os.WriteFile(filepath.Join(out, "source-skills.json"), raw, 0644)
	dungeons, e := catalog.LoadDungeons("../data/catalog/tutorial-dungeons.json", c.Source.Checksum)
	if e != nil {
		panic(e)
	}
	route, e := c.TutorialFor(p.Job, 0)
	if e != nil {
		panic(e)
	}
	d, e := dungeons.Find(route.Dungeon)
	if e != nil {
		panic(e)
	}
	for _, r := range d.Rooms {
		if [2]byte{r.X, r.Y} == d.Start {
			b, e := gamewire.StartMap(r, 1)
			if e != nil {
				panic(e)
			}
			os.WriteFile(filepath.Join(out, "start-map.bin"), b, 0644)
			fmt.Printf("start-map.bin %d bytes, source monsters %d\n", len(b), len(r.Monsters))
		}
	}
	os.WriteFile(filepath.Join(out, "dungeon-info.bin"), gamewire.DungeonInfo(d, 1), 0644)
}
