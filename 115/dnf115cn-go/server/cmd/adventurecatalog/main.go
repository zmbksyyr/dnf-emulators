// 从当前 PVF 导出冒险图鉴目录
// (contents/2023/adventurecollection/etc/adventurecollection.cos)。
// 只读 PVF,输出 ../data/catalog/adventure-collection.json。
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
	c, e := catalog.ImportAdventureCollection(a)
	if e != nil {
		panic(e)
	}
	b, e := json.MarshalIndent(c, "", " ")
	if e != nil {
		panic(e)
	}
	if e = os.WriteFile("../data/catalog/adventure-collection.json", b, 0644); e != nil {
		panic(e)
	}
	for _, mode := range []uint32{0, 1} {
		groups := c.Groups[mode]
		templates := 0
		for _, g := range groups {
			templates += len(g.Templates)
		}
		fmt.Printf("mode %d groups %d templates %d\n", mode, len(groups), templates)
	}
	if index, ok := c.Group(1, 100261068); ok {
		fmt.Printf("template 100261068 -> mode 1 group %d\n", index)
	} else {
		fmt.Printf("template 100261068 is absent from mode 1\n")
	}
	fmt.Printf("bytes %d\n", len(b))
}
