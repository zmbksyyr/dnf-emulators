// Read-only protocol fixture producer. Reads JSON from stdin and never opens a DB.
package main

import (
	"dnflocal/internal/gamewire"
	"encoding/json"
	"fmt"
	"os"
)

func main() {
	var request struct {
		Base []byte
		Rows []gamewire.SpaceRow
	}
	if err := json.NewDecoder(os.Stdin).Decode(&request); err != nil {
		panic(err)
	}
	section, err := gamewire.EquipmentDetailSection(request.Rows)
	if err != nil {
		panic(err)
	}
	if len(request.Base) < 378 || request.Base[363] != 0 {
		panic(fmt.Errorf("base must contain an empty equipment section"))
	}
	body := append([]byte(nil), request.Base[:363]...)
	body = append(body, section...)
	body = append(body, request.Base[378:]...)
	if err := json.NewEncoder(os.Stdout).Encode(body); err != nil {
		panic(err)
	}
}
