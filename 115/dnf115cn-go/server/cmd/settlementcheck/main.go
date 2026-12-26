package main

import (
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"os"
)

func main() {
	if err := os.WriteFile("../data/settlement-monster-v113.bin", gamewire.ClearRewardWithMonsterExperience(10689, 0, 0, 2750), 0600); err != nil {
		panic(err)
	}
	if err := os.MkdirAll("../data/settlement-v48-check", 0755); err != nil {
		panic(err)
	}
	if err := os.WriteFile("../data/settlement-v48-check/zero.bin", gamewire.TutorialZeroClearReward(), 0644); err != nil {
		panic(err)
	}
	if err := os.WriteFile("../data/settlement-v48-check/gold.bin", gamewire.TutorialClearReward(129, 47, 0), 0644); err != nil {
		panic(err)
	}
	items := []characters.Item{{Slot: 9, Template: 20002}, {Slot: 10, Template: 24002}, {Slot: 11, Template: 22002}}
	if err := os.WriteFile("../data/settlement-v48-check/quest.bin", gamewire.QuestFinished(3146, 3500, items...), 0644); err != nil {
		panic(err)
	}
}
