package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"os"
)

func main() {
	archive, err := pvf.LoadArchive(pvf.Options{Path: "../data/Script.inner.pvf", MaxBytes: 2 * 1024 * 1024 * 1024})
	if err != nil {
		panic(err)
	}
	resolved, err := catalog.ImportRandomOptions(archive)
	if err != nil {
		panic(err)
	}
	body, err := json.Marshal(resolved)
	if err != nil {
		panic(err)
	}
	if err = os.WriteFile("../data/catalog/random-options.json", body, 0644); err != nil {
		panic(err)
	}
	fmt.Printf("PVF random options groups=%d options=%d\n", len(resolved.Groups), len(resolved.Options))
}
