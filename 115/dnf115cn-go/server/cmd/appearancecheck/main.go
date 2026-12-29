// appearancecheck projects captured worn records through the production writer.
// Input is an audit fixture, never a runtime gameplay configuration.
package main

import (
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/json"
	"os"
)

func main() {
	var in struct {
		Basic []byte
		Name  string
		Items []characters.Item
	}
	if err := json.NewDecoder(os.Stdin).Decode(&in); err != nil {
		panic(err)
	}
	b, err := gamewire.BasicWithEquipment(in.Basic, in.Name, in.Items)
	if err != nil {
		panic(err)
	}
	if len(os.Args) == 1 {
		if err = json.NewEncoder(os.Stdout).Encode(b); err != nil {
			panic(err)
		}
		return
	}
	if err = os.WriteFile(os.Args[1], b, 0600); err != nil {
		panic(err)
	}
}
