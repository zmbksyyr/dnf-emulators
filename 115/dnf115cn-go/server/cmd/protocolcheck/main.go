// protocolcheck emits the production roster body for exact-client cursor
// verification. Unsafe adventure writers were removed after live crashes.
package main

import (
	"context"
	"dnflocal/internal/characters"
	"fmt"
	"os"
	"path/filepath"
)

func main() {
	if len(os.Args) != 3 {
		panic("usage: protocolcheck DATABASE OUTPUT_DIRECTORY")
	}
	store, err := characters.Open(os.Args[1])
	if err != nil {
		panic(err)
	}
	defer store.Close()
	roles, err := store.List(context.Background())
	if err != nil {
		panic(err)
	}
	for index := range roles {
		roles[index].Worn, err = store.Items(context.Background(), roles[index].ID)
		if err != nil {
			panic(err)
		}
	}
	roster, err := characters.List(roles)
	if err != nil {
		panic(err)
	}
	if len(roles) == 0 {
		panic("no account roles")
	}
	if err = os.MkdirAll(os.Args[2], 0755); err != nil {
		panic(err)
	}
	for name, body := range map[string][]byte{"roster.bin": roster} {
		if err = os.WriteFile(filepath.Join(os.Args[2], name), body, 0600); err != nil {
			panic(err)
		}
		fmt.Printf("%s %d\n", name, len(body))
	}
}
