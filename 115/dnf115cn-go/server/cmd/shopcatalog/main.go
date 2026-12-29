// 从当前 PVF 导出 NPC 商店目录(list/itemshop.lst + ItemShop/*.shp)。
// 只读 PVF,输出 ../data/catalog/shops.json。
package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/pvf"
	"encoding/json"
	"fmt"
	"os"
)

func main() {
	a, e := pvf.LoadArchive(pvf.Options{Path: "../data/Script.inner.pvf", MaxBytes: 2 * 1024 * 1024 * 1024})
	if e != nil {
		panic(e)
	}
	s, e := catalog.ImportShops(a)
	if e != nil {
		panic(e)
	}
	b, e := json.MarshalIndent(s, "", " ")
	if e != nil {
		panic(e)
	}
	if e = os.WriteFile("../data/catalog/shops.json", b, 0644); e != nil {
		panic(e)
	}
	items, priced, gaps := 0, 0, 0
	for _, shop := range s.Shops {
		gaps += len(shop.Pending)
		for _, tab := range shop.Tabs {
			for _, row := range tab.Items {
				items++
				if row.Price > 0 {
					priced++
				}
			}
		}
	}
	fmt.Printf("shops %d, tab rows %d, priced %d, gaps %d, bytes %d\n", len(s.Shops), items, priced, gaps, len(b))
	for _, id := range []uint32{2, 15} {
		d, ok := s.Shops[id]
		if !ok {
			continue
		}
		fmt.Printf("shop %d npc %d kind %q path %s pending %d\n", id, d.NPC, d.Kind, d.Path, len(d.Pending))
		for _, tab := range d.Tabs {
			for _, row := range tab.Items {
				if id == 15 && row.Slot > 20 {
					continue
				}
				fmt.Printf("   slot %d item %d price %d durability %d stackable %v %s\n",
					row.Slot, row.Template, row.Price, row.Durability, row.Stackable, row.Script)
			}
		}
	}
}
