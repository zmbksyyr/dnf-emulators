// shopcountcheck 写出 CMD707 的两种应答体,供**客户端自己的**读包器复验
// (userinfo_cursor_oracle.py 的 mode 707,起点 0x1456E8C80,读完六段后停在
// 0x1456E8F24 的提交点)。
//
// 产出:
//
//	shopcount-707.bin        当前实际发送的正文(1 分发标志 + 六段全 0)
//	shopcount-707-trim.bin   故意少一个 u32 —— 必须报 overrun,用来证明 oracle
//	                         真的会拦下错长度,而不是"怎么发都通过"
//	shopcount-707-plus.bin   故意多一个 u32 —— 必须报 trailing bytes
package main

import (
	"dnflocal/internal/gamewire"
	"fmt"
	"os"
	"path/filepath"
)

func main() {
	out := "../data/entry-check"
	if e := os.MkdirAll(out, 0755); e != nil {
		panic(e)
	}
	body := gamewire.ShopPurchaseCounts(nil)
	files := map[string][]byte{
		"shopcount-707.bin":      body,
		"shopcount-707-trim.bin": body[:len(body)-4],
		"shopcount-707-plus.bin": append(append([]byte(nil), body...), 0, 0, 0, 0),
	}
	for name, b := range files {
		if e := os.WriteFile(filepath.Join(out, name), b, 0644); e != nil {
			panic(e)
		}
		fmt.Printf("%s %d bytes\n", name, len(b))
	}
}
