package main

import (
	"context"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"fmt"
)

// Exact55 146463dc0/146463e40 write u16 bag slot, padded by transport to8.
// 1456eba90 consumes no success body after the dispatcher success byte.
func upgradeVault55(store *characters.Store, role int64, p []byte, inDungeon bool) ([]entryPacket, error) {
	if len(p) != 8 || inDungeon {
		return nil, fmt.Errorf("请在城镇或赛丽亚房间扩充金库")
	}
	for _, b := range p[2:] {
		if b != 0 {
			return nil, fmt.Errorf("金库扩容请求格式错误，未扣除道具")
		}
	}
	ctx := context.Background()
	item, _, e := store.UpgradeVault(ctx, role, binary.LittleEndian.Uint16(p))
	if e != nil {
		return nil, e
	}
	capacity, items, e := store.Vault(ctx, role)
	if e != nil {
		return nil, e
	}
	rows := make([]gamewire.ItemRecord, 0, len(items))
	for _, i := range items {
		rows = append(rows, gamewire.StoredItemRecord(i))
	}
	changed := gamewire.StoredItemRecord(item)
	if item.Quantity == 0 {
		changed = gamewire.EmptyItemRecord(item.Slot)
	}
	return []entryPacket{
		{"vault_upgrade_ticket_updated", 0, 14, gamewire.ItemList(0, []gamewire.ItemRecord{changed}, false)},
		{"vault_upgrade_capacity_updated", 0, 13, gamewire.PersonalVault(capacity, rows)},
		{"vault_upgrade_success", 1, 400, []byte{1}},
	}, nil
}
