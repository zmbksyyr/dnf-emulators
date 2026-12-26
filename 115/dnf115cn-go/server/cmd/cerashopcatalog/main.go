// 从当前 PVF 导出商城(点券)目录 etc/(r)cerashop.etc,输出 ../data/catalog/cerashop.json。
// 只读 PVF。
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
	s, e := catalog.ImportCeraShop(a)
	if e != nil {
		fmt.Println("import error:", e)
		for _, note := range s.Pending {
			fmt.Println("  pending:", note)
		}
		os.Exit(1)
	}
	b, e := json.MarshalIndent(s, "", " ")
	if e != nil {
		panic(e)
	}
	if e = os.WriteFile("../data/catalog/cerashop.json", b, 0644); e != nil {
		panic(e)
	}
	fmt.Printf("source %s checksum %s\n", s.Source.Path, s.Source.Checksum)
	fmt.Printf("products %d, pending notes %d, bytes %d\n", len(s.Products), len(s.Pending), len(b))
	for _, note := range s.Pending {
		fmt.Println("  pending:", note)
	}
	for _, id := range s.SortedCommodities() {
		p := s.Products[id]
		if p.CommodityID < 107000 && p.CommodityID > 106900 {
			fmt.Printf("   commodity %d item %d count %d cera %d %s\n", p.CommodityID, p.ItemID, p.Count, p.CeraPrice, p.Section)
		}
	}
}
