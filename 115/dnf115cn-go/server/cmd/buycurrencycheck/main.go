package main

import (
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/json"
	"os"
)

func main() {
	if e := json.NewEncoder(os.Stdout).Encode(gamewire.BoughtItem(103031, characters.Item{Slot: 65, Template: 2680313, Quantity: 1}, 0, 922219)); e != nil {
		panic(e)
	}
}
