// 一次性离线校验:用隔离存档的临时副本重放 2026-09-16 抓到的 CMD21 明文
// (西海岸武器店 EquipmentShop1 的 [item] 1 [index] 3161),确认解析、商店目录
// 命中、扣金币与入库全链路可用。不连客户端,不改原库。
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
	"time"
)

func main() {
	root := os.Args[1]
	role := int64(10)
	if len(os.Args) > 2 {
		fmt.Sscanf(os.Args[2], "%d", &role)
	}
	src := filepath.Join(root, "data", "diagnostic-v64", "characters.sqlite")
	tmp := filepath.Join(os.TempDir(), "buycheck.sqlite")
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
	shops, e := catalog.LoadShops(filepath.Join(root, "data/catalog/shops.json"), starter.Source.Checksum)
	if e != nil {
		panic(e)
	}
	store, e := characters.Open(tmp)
	if e != nil {
		panic(e)
	}
	defer store.Close()
	ctx := context.Background()
	// 2026-09-16 实测明文(21 有效字节 + 3 填充):
	// itemIndex=3161、data=1、shopIndex=2、npcIndex=1、packetType=7、slotId=1
	raw, e := hex.DecodeString("590c00000100000002000000010000000701000000000000")
	if e != nil {
		panic(e)
	}
	req, e := characters.DecodeBuyRequest(raw)
	if e != nil {
		panic(e)
	}
	shopItem, e := shops.Item(req.Shop, int32(req.NPC), req.Slot, req.Template)
	out := map[string]any{"request": req, "shop_item": shopItem}
	if e != nil {
		out["error"] = e.Error()
	} else {
		before, _ := store.Gold(ctx, role)
		itemsBefore, _ := store.Items(ctx, role)
		origin := fmt.Sprintf("shop:%d:%d:%d:%d", req.Shop, req.NPC, req.Slot, time.Now().UnixNano())
		slotMin, slotMax, pageOK := characters.StackableSlotRange(shopItem.Kind)
		if shopItem.Stackable && !pageOK {
			out["error"] = fmt.Sprintf("shop item kind %q has no sourced bag page", shopItem.Kind)
		} else {
			purchased, gold, buyErr := store.BuyItem(ctx, role, origin, req, shopItem.Price, shopItem.Durability, shopItem.Stackable, shopItem.StackLimit, slotMin, slotMax)
			out["gold_before"] = before
			out["bag_before"] = len(itemsBefore)
			if buyErr != nil {
				out["error"] = buyErr.Error()
			} else {
				out["purchased"] = purchased
				out["gold_after"] = gold
				out["bag_page"] = []uint16{slotMin, slotMax}
				cera, readErr := store.StoredCera(ctx, role)
				if readErr != nil {
					panic(readErr)
				}
				secondary, readErr := store.SecondaryCurrency(ctx, role)
				if readErr != nil {
					panic(readErr)
				}
				out["ack_hex"] = fmt.Sprintf("%x", gamewire.BoughtItem(gold, purchased.Item, secondary, cera))
			}
		}
	}
	j, _ := json.MarshalIndent(out, "", " ")
	fmt.Println(string(j))
}
