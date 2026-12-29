// Command odysseycatalog projects Arad Odyssey out of the current archive.
//
// Two outputs, both source derived:
//   - data/catalog/odyssey.json          the rule file plus the odyssey dungeons
//   - data/catalog/odyssey-dungeons.json the maze/monster projection
//
// With -merge-gameplay the odyssey dungeons' monsters and items are folded into
// data/catalog/gameplay.json so the server can run those dungeons, exactly the
// way cmd/questdungeons folds the story mazes in.
package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/pvf"
	"encoding/json"
	"flag"
	"fmt"
	"os"
	"sort"
)

func main() {
	mergeGameplay := flag.Bool("merge-gameplay", false, "fold odyssey monsters and items into gameplay.json")
	archivePath := flag.String("archive", "../data/Script.inner.pvf", "current PVF")
	flag.Parse()

	a, e := pvf.LoadArchive(pvf.Options{Path: *archivePath, MaxBytes: 2 * 1024 * 1024 * 1024})
	if e != nil {
		panic(e)
	}
	rules, e := catalog.ImportOdyssey(a)
	if e != nil {
		panic(e)
	}
	dungeons, pending, e := catalog.ImportOdysseyDungeons(a, rules)
	if e != nil {
		panic(e)
	}
	rules.Pending = append(rules.Pending, pending...)
	fmt.Printf("odyssey levels=%d dungeons=%d quest tiers=%d branch tiers=%d level actions=%d level rewards=%d pending=%d\n",
		len(rules.DungeonByLevel), len(dungeons.Dungeons), len(rules.QuestClear), len(rules.BranchQuest),
		len(rules.LevelAction), len(rules.LevelReward), len(rules.Pending))
	fmt.Printf("creation limit=%d monthly=%d adventurer level=%d create reward=%v complete reward=%v\n",
		rules.MaxCreationCount, rules.MaxMonthlyCreation, rules.AdventurerLevel, rules.CreateReward, rules.CompleteReward)
	fmt.Printf("banned towns=%d banned world maps=%d enterable normal dungeons=%d connectable channel types=%d\n",
		len(rules.BanTownArea), len(rules.BanWorldMap), len(rules.EnterableDungeon), len(rules.ConnectableChannelType))
	for _, entry := range rules.DungeonByLevel {
		fmt.Printf("  level %3d -> dungeon %d\n", entry.Level, entry.Dungeon)
	}
	for _, tier := range rules.QuestClear {
		fmt.Printf("  quest clear tier level %d: %v\n", tier.Level, tier.Quests)
	}
	for _, tier := range rules.BranchQuest {
		fmt.Printf("  branch tier level %d: %+v\n", tier.Level, tier.Quests)
	}
	for _, entry := range rules.LevelReward {
		fmt.Printf("  level reward %d -> item %d\n", entry.Level, entry.Item)
	}
	var rewardIDs []uint32
	for id := range rules.RewardItems {
		rewardIDs = append(rewardIDs, id)
	}
	sort.Slice(rewardIDs, func(i, j int) bool { return rewardIDs[i] < rewardIDs[j] })
	for _, id := range rewardIDs {
		def := rules.RewardItems[id]
		fmt.Printf("  reward item %d stackable=%v kind=%q stackLimit=%d path=%s\n", id, def.Stackable, def.Kind, def.StackLimit, def.Path)
	}
	for _, entry := range rules.LevelAction {
		fmt.Printf("  level action %d: %v\n", entry.Level, entry.Actions)
	}
	for _, p := range rules.Pending {
		fmt.Println("PENDING " + p)
	}

	b, e := json.Marshal(rules)
	if e != nil {
		panic(e)
	}
	if e = os.WriteFile("../data/catalog/odyssey.json", b, 0644); e != nil {
		panic(e)
	}
	b, e = json.Marshal(dungeons)
	if e != nil {
		panic(e)
	}
	if e = os.WriteFile("../data/catalog/odyssey-dungeons.json", b, 0644); e != nil {
		panic(e)
	}
	if !*mergeGameplay {
		return
	}
	g, e := catalog.LoadGameplay("../data/catalog/gameplay.json", a.Snapshot().Checksum)
	if e != nil {
		panic(e)
	}
	addedMonsters, addedItems := 0, 0
	for _, one := range dungeons.Dungeons {
		additional, err := catalog.ImportGameplay(a, catalog.Dungeons{Source: dungeons.Source, Dungeons: []catalog.Dungeon{one}})
		if err != nil {
			fmt.Printf("PENDING gameplay for odyssey dungeon %d: %v\n", one.ID, err)
			continue
		}
		for k, v := range additional.Monsters {
			if _, ok := g.Monsters[k]; !ok {
				addedMonsters++
			}
			g.Monsters[k] = v
		}
		for k, v := range additional.Items {
			if _, ok := g.Items[k]; !ok {
				addedItems++
			}
			g.Items[k] = v
		}
	}
	b, e = json.Marshal(g)
	if e != nil {
		panic(e)
	}
	if e = os.WriteFile("../data/catalog/gameplay.json", b, 0644); e != nil {
		panic(e)
	}
	fmt.Printf("merged odyssey monsters=+%d items=+%d total monsters=%d items=%d\n", addedMonsters, addedItems, len(g.Monsters), len(g.Items))
}
