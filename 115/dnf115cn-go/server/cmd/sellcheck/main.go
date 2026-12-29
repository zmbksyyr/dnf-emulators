// 一次性离线校验:用隔离存档的临时副本重放 2026-09-16 v75 抓到的 CMD22 明文,
// 确认解析、成交与金币结算全链路可用。不连客户端,不改原库。
package main

import (
	"context"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
)

func main() {
	root := os.Args[1]
	src := filepath.Join(root, "data", "diagnostic-v64", "characters.sqlite")
	tmp := filepath.Join(os.TempDir(), "sellcheck.sqlite")
	b, e := os.ReadFile(src)
	if e != nil {
		panic(e)
	}
	if e = os.WriteFile(tmp, b, 0644); e != nil {
		panic(e)
	}
	defer os.Remove(tmp)
	starter, e := catalog.LoadStarter(filepath.Join(root, "data/catalog/starter.json"), "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07")
	if e != nil {
		panic(e)
	}
	gameplay, e := catalog.LoadGameplay(filepath.Join(root, "data/catalog/gameplay.json"), starter.Source.Checksum)
	if e != nil {
		panic(e)
	}
	store, e := characters.Open(tmp)
	if e != nil {
		panic(e)
	}
	defer store.Close()
	ctx := context.Background()
	raw, e := hex.DecodeString("e8030000e803000001000a00010000001700000000000000")
	if e != nil {
		panic(e)
	}
	req, e := characters.DecodeSellRequest(raw)
	if e != nil {
		panic(e)
	}
	before, _ := store.Gold(ctx, 9)
	sold, gold, e := store.SellItems(ctx, 9, req, gameplay.SaleValue)
	out := map[string]any{"request": req, "gold_before": before, "gold_after": gold, "sold": sold}
	if e != nil {
		out["error"] = e.Error()
	} else {
		ack := gamewire.SoldItems(gold, sold)
		out["ack_hex"] = fmt.Sprintf("%x", ack)
		for _, r := range sold {
			value, price, _ := gameplay.ItemPrices(r.Template)
			out[fmt.Sprintf("prices_%d", r.Template)] = map[string]uint32{"value": value, "price": price}
		}
	}
	j, _ := json.MarshalIndent(out, "", " ")
	fmt.Println(string(j))
}
