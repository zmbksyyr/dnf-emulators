package main

import (
	"context"
	"database/sql"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"path/filepath"
	"sort"
	"testing"
)

const boosterSource = "1efd0c5a1d8250656f66a874069387218766104cad515efaf1751bf3ebdc9e07"

// usableBoosterBox 从当前 PVF 的商店货架里挑一件"放进背包双击就能用"的开箱道具:
//   - [buy opened booster] 的箱子开箱发生在购买时,客户端在背包里不理会它;
//   - [expiration date] 已过期的物品客户端也不放行。
//
// 这两个标记都由 catalog.LoadShops 从当前 PVF 读出来,这里不写死任何模板号。
func usableBoosterBox(t *testing.T, shops catalog.Shops) catalog.ShopItem {
	t.Helper()
	var found []catalog.ShopItem
	for _, shop := range shops.Shops {
		for _, tab := range shop.Tabs {
			for _, row := range tab.Items {
				if len(row.Booster) > 0 && !row.BuyOpened && row.Expires == "" {
					found = append(found, row)
				}
			}
		}
	}
	if len(found) == 0 {
		t.Fatal("the current PVF has no bag-usable [booster info] item")
	}
	sort.Slice(found, func(i, j int) bool { return found[i].Template < found[j].Template })
	return found[0]
}

// 开箱整条链路(抽奖 → 事务 → 应答)必须说的是同一件事:应答头里的"使用物"是刚被消耗
// 掉的那个箱子(模板号 + 格号),结果行里是真正落进背包的奖励与数量。
//
// 2026-09-16 实测的反例:应答头里传奖励模板时,客户端拿它跟自己记着的开箱目标比对
// 失败,于是箱子既不消耗也不刷新背包;行内按 7 字节错位读,结果窗的数量是随机值。
func TestOpenBoosterAnswersWithTheConsumedBoxAndTheGrantedReward(t *testing.T) {
	ctx := context.Background()
	shops, err := catalog.LoadShops("../../../data/catalog/shops.json", boosterSource)
	if err != nil {
		t.Fatal(err)
	}
	gameplay, err := catalog.LoadGameplay("../../../data/catalog/gameplay.json", boosterSource)
	if err != nil {
		t.Fatal(err)
	}
	resolve := func(template uint32) (catalog.Item, bool) {
		if item, ok := gameplay.Items[template]; ok {
			return item, true
		}
		if row, ok := shops.ItemByTemplate(template); ok {
			return catalog.Item{ID: row.Template, Kind: row.Kind, Stackable: row.Stackable, StackLimit: row.StackLimit}, true
		}
		return catalog.Item{}, false
	}
	row := usableBoosterBox(t, shops)

	path := filepath.Join(t.TempDir(), "booster-ack.db")
	store, err := characters.Open(path)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { store.Close() })
	if err = store.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	role, err := store.Create(ctx, "BoosterAck", 16, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	// 箱子放在哪个格不影响开箱,取可堆叠页的第一个空位。
	const slot = uint16(65)
	raw, err := sql.Open("sqlite", path)
	if err != nil {
		t.Fatal(err)
	}
	if _, err = raw.Exec("INSERT INTO stackable_items VALUES(?,?,?,1)", role.ID, slot, row.Template); err != nil {
		t.Fatal(err)
	}
	raw.Close()

	box, granted, err := openBooster(store, role.ID, slot, row.Template, row, resolve)
	if err != nil {
		t.Fatal(err)
	}
	if len(granted) == 0 {
		t.Fatal("a successful open must grant at least one reward")
	}
	if box.Slot != slot || box.Quantity != 0 {
		t.Fatalf("box after the open = slot %d quantity %d, want slot %d emptied", box.Slot, box.Quantity, slot)
	}

	body := gamewire.UsedBooster(slot, row.Template, granted)
	if got := binary.LittleEndian.Uint32(body[3:]); got != row.Template {
		t.Fatalf("answer carries used template %d, want the consumed box %d", got, row.Template)
	}
	if got := binary.LittleEndian.Uint16(body[7:]); got != slot {
		t.Fatalf("answer carries used slot %d, want %d", got, slot)
	}
	if got := binary.LittleEndian.Uint16(body[17:]); got != uint16(len(granted)) {
		t.Fatalf("answer carries %d rows, want %d", got, len(granted))
	}
	rows := body[19:]
	for index, reward := range granted {
		at := index * 15
		if got := binary.LittleEndian.Uint32(rows[at:]); got != reward.Template {
			t.Fatalf("row %d template = %d, want %d", index, got, reward.Template)
		}
		if got := binary.LittleEndian.Uint32(rows[at+4:]); got != reward.Count {
			t.Fatalf("row %d quantity = %d, want %d", index, got, reward.Count)
		}
	}

	// 应答不能只是"看起来对":同一时刻库里也必须是箱子没了、奖励在。
	items, err := store.Items(ctx, role.ID)
	if err != nil {
		t.Fatal(err)
	}
	for _, item := range items {
		if item.Space == 0 && item.Slot == slot {
			t.Fatalf("slot %d still holds template %d after the open", slot, item.Template)
		}
	}
	for _, reward := range granted {
		found := false
		for _, item := range items {
			if item.Slot == reward.Slot && item.Template == reward.Template && item.Quantity >= reward.Count {
				found = true
			}
		}
		if !found {
			t.Fatalf("reward %+v is not in the bag after the open", reward)
		}
	}
}

// 开箱奖励的种类必须都能落页:当前 PVF 里 4092 个带 [booster info] 的箱子,任何一个
// 奖励落不了页,那一箱就整次开不了(2026-09-16 统计:规则只有 [material]/[waste]
// 两条时,885 个箱子完全开不了)。
//
// 这条测试把"还不能落页的种类"锁成一份显式清单:种类从当前 PVF 现算,清单以外的
// 种类一旦出现就失败;清单里的每一条都必须写明为什么还没接(见 bag_move.go 注释)。
func TestEveryBoosterRewardKindResolvesToAPage(t *testing.T) {
	shops, err := catalog.LoadShops("../../../data/catalog/shops.json", boosterSource)
	if err != nil {
		t.Fatal(err)
	}
	// 参考实现的特殊分支与本客户端页序对不上,暂不采信(见 characters.StackableSlotRange)。
	knownGap := map[string]bool{
		"[flag gem]":            true,
		"[material expert job]": true,
		"[avatar emblem]":       true,
		"[quest]":               true,
	}
	boxes, blocked, unplaceable := 0, 0, 0
	seen := map[string]int{}
	seenBox := map[string]int{}
	for _, shop := range shops.Shops {
		for _, tab := range shop.Tabs {
			for _, row := range tab.Items {
				if len(row.Booster) == 0 {
					continue
				}
				boxes++
				blockedHere := false
				for _, entry := range row.Booster {
					def, ok := shops.ItemByTemplate(entry.Template)
					if !ok {
						t.Fatalf("booster %d rewards template %d with no catalog definition", row.Template, entry.Template)
					}
					if !def.Stackable {
						continue // 装备走 9-64,不在 StackableSlotRange 里
					}
					if _, _, ok := characters.StackableSlotRange(def.Kind); !ok {
						seen[def.Kind]++
						blockedHere = true
						if !knownGap[def.Kind] {
							t.Errorf("booster %d rewards kind %q which has no page mapping", row.Template, def.Kind)
						}
					}
				}
				if blockedHere {
					blocked++
					for _, entry := range row.Booster {
						if def, ok := shops.ItemByTemplate(entry.Template); ok && def.Stackable {
							if _, _, ok := characters.StackableSlotRange(def.Kind); !ok {
								seenBox[def.Kind]++
							}
						}
					}
				} else {
					_ = unplaceable
				}
			}
		}
	}
	t.Logf("boxes=%d, boxes with an unmapped reward=%d, kinds=%v", boxes, blocked, seen)
	if boxes == 0 {
		t.Fatal("the current PVF has no [booster info] boxes at all")
	}
	if blocked > boxes/5 {
		t.Fatalf("%d of %d boxes still have an unmapped reward kind — the gap is growing, see bag_move.go", blocked, boxes)
	}
}

// 结果行里的数量必须是"这次开出多少",不是落位后那一摞的总数。
//
// 2026-09-16 实测的反例:背包里已经有一个同种奖励时,服务端把合并后的总数(2)写进了
// 应答行,客户端结果窗于是显示"×2",而这次其实只开出 1 个。
func TestOpenBoosterRowCountIsTheGrantNotTheMergedStack(t *testing.T) {
	ctx := context.Background()
	shops, err := catalog.LoadShops("../../../data/catalog/shops.json", boosterSource)
	if err != nil {
		t.Fatal(err)
	}
	gameplay, err := catalog.LoadGameplay("../../../data/catalog/gameplay.json", boosterSource)
	if err != nil {
		t.Fatal(err)
	}
	resolve := func(template uint32) (catalog.Item, bool) {
		if item, ok := gameplay.Items[template]; ok {
			return item, true
		}
		if row, ok := shops.ItemByTemplate(template); ok {
			return catalog.Item{ID: row.Template, Kind: row.Kind, Stackable: row.Stackable, StackLimit: row.StackLimit}, true
		}
		return catalog.Item{}, false
	}
	row := usableBoosterBox(t, shops)

	path := filepath.Join(t.TempDir(), "booster-merge.db")
	store, err := characters.Open(path)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { store.Close() })
	if err = store.OpenGameplay(ctx); err != nil {
		t.Fatal(err)
	}
	role, err := store.Create(ctx, "BoosterMerge", 16, make([]byte, 12))
	if err != nil {
		t.Fatal(err)
	}
	raw, err := sql.Open("sqlite", path)
	if err != nil {
		t.Fatal(err)
	}
	// 格子:箱子在 65,每条奖励模板先各放一个在材料页(121 起),制造"会合并"的局面。
	if _, err = raw.Exec("INSERT INTO stackable_items VALUES(?,65,?,1)", role.ID, row.Template); err != nil {
		t.Fatal(err)
	}
	before := map[uint32]uint32{}
	for index, entry := range row.Booster {
		if _, seen := before[entry.Template]; seen {
			continue
		}
		at := uint16(121 + index)
		if _, err = raw.Exec("INSERT INTO stackable_items VALUES(?,?,?,1)", role.ID, at, entry.Template); err != nil {
			t.Fatal(err)
		}
		before[entry.Template] = 1
	}
	raw.Close()

	box, granted, err := openBooster(store, role.ID, 65, row.Template, row, resolve)
	if err != nil {
		t.Fatal(err)
	}
	if len(granted) != 1 {
		t.Fatalf("granted %+v, want exactly one reward", granted)
	}
	var table uint32
	for _, entry := range row.Booster {
		if entry.Template == granted[0].Template {
			table = entry.Count
		}
	}
	if table == 0 {
		t.Fatalf("reward %d is not in the box's own [booster info] table", granted[0].Template)
	}
	if granted[0].Count != table {
		t.Fatalf("granted count = %d, want the table's %d", granted[0].Count, table)
	}
	body := gamewire.UsedBooster(65, row.Template, granted)
	if got := binary.LittleEndian.Uint32(body[19+4:]); got != table {
		t.Fatalf("row quantity = %d, want the granted %d", got, table)
	}
	// 库里那一摞此时是"原有的 + 这次开出的",比应答行里的数量大——正是要区分开的两件事。
	items, err := store.Items(ctx, role.ID)
	if err != nil {
		t.Fatal(err)
	}
	stack := uint32(0)
	for _, item := range items {
		if item.Template == granted[0].Template {
			stack = item.Quantity
		}
	}
	if stack < before[granted[0].Template]+table {
		t.Fatalf("bag stack = %d, want at least the pre-existing %d plus the granted %d",
			stack, before[granted[0].Template], table)
	}
	if box.Quantity != 0 {
		t.Fatalf("box left %d, want it emptied", box.Quantity)
	}
}
