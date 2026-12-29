// cerapurchasecheck 写出 CMD64(点券商店购买)应答体的几种长度,供**客户端自己的**
// 读包器复验(userinfo_cursor_oracle.py 的 mode 64:起点 0x1456B6B20,读完尾部那个
// u8 之后停在 0x1456B6C8F)。
//
// 产出:
//
//	cerapurchase-64.bin        当前实际发送的 37 字节成功体([season package] 106981 → 490720252 ×1)
//	cerapurchase-64-avatar.bin 时装商品 628002(→ 412600242 ×3)的同形成功体,数量走尾部第 ③ 个 u32
//	cerapurchase-64-bonus.bin  带 1 条"商城购物奖励"赠品行的 45 字节形状(尾部三字段跟着后移)
//	cerapurchase-64-trim.bin   故意少 1 个尾字节(36)—— 必须报 overrun
//	cerapurchase-64-plus.bin   故意多 1 个尾字节(38)—— 必须报 trailing bytes
//
// 商品号/数量/是否时装一律从 data/catalog/cerashop.json 读,不在本文件里写死。
package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/gamewire"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
)

func main() {
	root := "../"
	if len(os.Args) > 1 {
		root = os.Args[1]
	}
	out := filepath.Join(root, "data", "entry-check")
	if e := os.MkdirAll(out, 0755); e != nil {
		panic(e)
	}
	// 只取目录自己记录的 PVF 校验和,避免在这里写死哈希。
	raw, e := os.ReadFile(filepath.Join(root, "data/catalog/starter.json"))
	if e != nil {
		panic(e)
	}
	var header struct {
		Source struct {
			Checksum string `json:"Checksum"`
		} `json:"Source"`
	}
	if e = json.Unmarshal(raw, &header); e != nil {
		panic(e)
	}
	if header.Source.Checksum == "" {
		panic("data/catalog/starter.json has no Source.Checksum")
	}
	shop, e := catalog.LoadCeraShop(filepath.Join(root, "data/catalog/cerashop.json"), header.Source.Checksum)
	if e != nil {
		panic(e)
	}
	plain, ok := shop.Product(106981)
	if !ok {
		panic("commodity 106981 absent from the local cera shop catalog")
	}
	avatar, ok := shop.Product(628002)
	if !ok {
		panic("commodity 628002 absent from the local cera shop catalog")
	}
	quantity := plain.Count
	if quantity == 0 {
		quantity = 1
	}
	avatarQuantity := avatar.Count
	if avatarQuantity == 0 {
		avatarQuantity = 1
	}
	body := gamewire.CeraPurchaseAck(gamewire.CeraCategoryAll, plain.CommodityID, quantity, nil)
	files := []struct {
		name string
		data []byte
	}{
		{"cerapurchase-64.bin", body},
		{"cerapurchase-64-avatar.bin", gamewire.CeraPurchaseAck(gamewire.CeraCategoryAll, avatar.CommodityID, avatarQuantity, nil)},
		{"cerapurchase-64-bonus.bin", gamewire.CeraPurchaseAck(gamewire.CeraCategoryAll, plain.CommodityID, quantity,
			[]gamewire.CeraRewardRow{{ItemID: avatar.ItemID, Count: avatar.Count}})},
		{"cerapurchase-64-trim.bin", body[:len(body)-1]},
		{"cerapurchase-64-plus.bin", append(append([]byte(nil), body...), 0)},
	}
	for _, f := range files {
		if e := os.WriteFile(filepath.Join(out, f.name), f.data, 0644); e != nil {
			panic(e)
		}
		fmt.Printf("%-32s %3d bytes  %s\n", f.name, len(f.data), hex.EncodeToString(f.data))
	}
	fmt.Printf("\nplain  commodity=%d item=%d count=%d kind=%q section=%q\n",
		plain.CommodityID, plain.ItemID, plain.Count, plain.Kind, plain.Section)
	fmt.Printf("avatar commodity=%d item=%d count=%d kind=%q section=%q\n",
		avatar.CommodityID, avatar.ItemID, avatar.Count, avatar.Kind, avatar.Section)
}
