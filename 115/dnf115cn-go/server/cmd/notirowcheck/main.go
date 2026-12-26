// notirowcheck 写出 NOTI13 / NOTI14 的单行"真形状"和几种反例长度,供**客户端自己的**
// 读包器复验(userinfo_cursor_oracle.py 的 mode 13 / mode 14)。
//
// 读序来自 DNF.exe 55.9.19.0:
//
//	NOTI14 行循环 0x14573FD40…0x145741C3A(回边 `jmp 0x14573FD40`):
//	  0x14573FCBC call 0x147244140  u8   空间号
//	  0x14573FCC6 call 0x147245070  u16  条数
//	  0x14573FD58 call 0x147244330  212  物品记录(edx=0xd4)
//	  0x14573FDC5 call 0x145E50B70  第一段长度前缀块(空间 1/0x32 恒带,空间 3 看类型 ≤ 11)
//	  0x14573FDE5 call 0x145E50BB0  第二段长度前缀块(同上)
//	  0x14573FDF4 call 0x145F17180  物品表类型 <= 0xb 的判定
//	  0x14573FE02 call 0x1472442F0  u32  仅当上面为真才读(= 时装/宠物这类)
//
//	NOTI13 行循环 0x14572DB00 起同理(`0x14572DB48`/`0x14572DB65` 两段块,`0x14572DB79`
//	尾部 u32 的开关是"空间 ∈ {1,3}");列表头是 u8 类型 + u16 值 + u16 条数。
//
// 所以"时装行"(空间 1)= 1+2+212+4+4+4 = 227 字节;"普通装备行"(空间 3)= 3+212 = 215。
//
// 产出(物品记录的商品号全部来自 data/catalog/cerashop.json,不写死):
//
//	noti14-row-full-227.bin        空间 1 + 时装:真形状(flag=1 时应读满)
//	noti14-row-full-223.bin        空间 1 + 类型 > 11:212+两个空块(flag=0 时应读满)
//	noti14-row-space3-full-227.bin 空间 3 + 时装:同样 227(flag=1 时应读满)
//	noti14-row-space3-gear-215.bin 空间 3 + 普通装备:纯 212 + 表头(flag=0 时应读满)
//	noti14-row-legacy-219.bin      修正前的形状(空间 1,只有尾部 u32):必须报 overrun
//	noti14-row-trim-226.bin        真形状少 1 字节:必须报 overrun
//	noti14-row-plus-228.bin        真形状多 1 字节:必须报 trailing
//	noti13-avatar-list-full-229.bin NOTI13 列表体(list 1)+ 一条时装行:应读满
//	noti13-avatar-list-legacy-221.bin 同上前一版形状(5+216):必须报 overrun
//	noti14-worn-avatar-first-439.bin 空间 3 两行(先时装后普通装备),即"身上带着时装时
//	                               服务端现在发出的那一包"(channelprobe.spaceRowsFor):
//	                               flag=1 时应报 trailing 227/439 —— 正好证明时装那条行
//	                               占满 224 字节、下一行从 227 开始,不早不晚。
//	noti14-worn-gear-first-439.bin  同一包的相反顺序:flag=0 时应报 trailing 215/439。
package main

import (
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
	root := "../"
	if len(os.Args) > 1 {
		root = os.Args[1]
	}
	out := filepath.Join(root, "data", "entry-check")
	if e := os.MkdirAll(out, 0755); e != nil {
		panic(e)
	}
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
	// 628002 = [avatar] 分区里的武器装扮。v79 已取证 `[weapon avatar]` 的类型编号是 10(<= 11),
	// 所以它的行是"212 + 一个 u32"那一档。
	product, ok := shop.Product(628002)
	if !ok {
		panic("commodity 628002 absent from the local cera shop catalog")
	}
	row := gamewire.StoredItemRecord(characters.Item{Space: 1, Slot: 11, Template: product.ItemID})
	full := gamewire.SpaceItemUpdate(1, []gamewire.SpaceRow{{Record: row, TableTypeAtMostEleven: true}})
	// "普通装备"这两条用的记录与上面**同一条**:类型 ≤ 11 与否是客户端拿物品号查出来的
	// (`0x145F17180`),造 fixture 时无法也没有必要在字节里区分,oracle 用第二个参数
	// `flag`(0/1)模拟这次查表的结果。记录内容不参与游标算术。
	fullPlainType := gamewire.SpaceItemUpdate(1, []gamewire.SpaceRow{{Record: row}})
	spaceThreeFull := gamewire.SpaceItemUpdate(3, []gamewire.SpaceRow{{Record: row, TableTypeAtMostEleven: true}})
	spaceThreeGear := gamewire.SpaceItemUpdate(3, []gamewire.SpaceRow{{Record: row}})
	// 空间 3 的两行包:一条已装备的时装 + 一条普通装备。行序两种都出,让 oracle 的
	// "读完一行就停"分别在 227 / 215 处给出边界,合起来证明相邻两行之间没有漂移。
	// 这正是 channelprobe 里 spaceRowsFor(3) 送去 gamewire.SpaceItemUpdate 的形状。
	wornAvatarFirst := gamewire.SpaceItemUpdate(3, []gamewire.SpaceRow{
		{Record: row, TableTypeAtMostEleven: true},
		{Record: gamewire.StoredItemRecord(characters.Item{Space: 3, Slot: 12, Template: 1000})},
	})
	wornGearFirst := gamewire.SpaceItemUpdate(3, []gamewire.SpaceRow{
		{Record: gamewire.StoredItemRecord(characters.Item{Space: 3, Slot: 12, Template: 1000})},
		{Record: row, TableTypeAtMostEleven: true},
	})
	legacy := gamewire.SpaceItemUpdate(1, []gamewire.SpaceRow{{Record: row, TableTypeAtMostEleven: true, SuppressBlocks: true}})
	avatarList := gamewire.AvatarInventoryList(0, []gamewire.SpaceRow{{Record: row, TableTypeAtMostEleven: true}})
	legacyList := gamewire.AvatarInventoryList(0, []gamewire.SpaceRow{{Record: row, TableTypeAtMostEleven: true, SuppressBlocks: true}})
	files := []struct {
		name string
		data []byte
	}{
		{"noti14-row-full-227.bin", full},
		{"noti14-row-full-223.bin", fullPlainType},
		{"noti14-row-space3-full-227.bin", spaceThreeFull},
		{"noti14-row-space3-gear-215.bin", spaceThreeGear},
		{"noti14-row-legacy-219.bin", legacy},
		{"noti14-row-trim-226.bin", full[:len(full)-1]},
		{"noti14-row-plus-228.bin", append(append([]byte(nil), full...), 0)},
		{"noti13-avatar-list-full-229.bin", avatarList},
		{"noti13-avatar-list-legacy-221.bin", legacyList},
		{"noti14-worn-avatar-first-439.bin", wornAvatarFirst},
		{"noti14-worn-gear-first-439.bin", wornGearFirst},
	}
	for _, f := range files {
		if e := os.WriteFile(filepath.Join(out, f.name), f.data, 0644); e != nil {
			panic(e)
		}
		fmt.Printf("%-30s %3d bytes  %s\n", f.name, len(f.data), hex.EncodeToString(f.data[:12])+"…")
	}
	fmt.Printf("\nrecord template=%d (commodity %d, %s)\n", product.ItemID, product.CommodityID, product.Kind)
}
