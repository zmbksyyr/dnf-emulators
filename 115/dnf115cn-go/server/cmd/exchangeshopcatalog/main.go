package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"os"
)

func main() {
	check := func(e error) {
		if e != nil {
			panic(e)
		}
	}
	a, e := pvf.LoadArchive(pvf.Options{Path: "../data/Script.inner.pvf", MaxBytes: 2 * 1024 * 1024 * 1024})
	check(e)
	s, e := catalog.ImportShops(a)
	check(e)
	n, pending := 0, 0
	for _, shop := range s.Shops {
		for _, tab := range shop.Tabs {
			for _, item := range tab.Items {
				if len(item.PurchaseMaterials) > 0 {
					n++
				}
				if item.PurchasePending != "" {
					pending++
				}
			}
		}
	}
	b, e := json.Marshal(s)
	check(e)
	check(os.WriteFile("../data/catalog/shops-v118.json", b, 0600))
	fmt.Printf("shops=%d exchange_rows=%d conditional_pending=%d\n", len(s.Shops), n, pending)
}
