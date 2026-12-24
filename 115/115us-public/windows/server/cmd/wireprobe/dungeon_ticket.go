package main

import (
	"context"
	"dfolan/internal/catalog"
	"dfolan/internal/database"
	"dfolan/internal/dungeon"
	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
	"dfolan/internal/localgm"
	"encoding/json"
	"fmt"
	"log"
	"os"
	"sync/atomic"
	"time"
)

var dungeonTicketFree atomic.Bool

func loadDungeonTicketPolicy() {
	dungeonTicketFree.Store(os.Getenv("DFO_DUNGEON_TICKET_FREE") == "1")
	log.Printf("dungeon ticket policy loaded: free=%v (default=false)", dungeonTicketFree.Load())
}

func dungeonTicketSwitch(req localgm.Request) localgm.Result {
	var body struct {
		Free *bool `json:"free"`
	}
	if len(req.Body) > 0 {
		if err := json.Unmarshal(req.Body, &body); err != nil {
			return localgm.Failure(400, err)
		}
	}
	if body.Free != nil {
		dungeonTicketFree.Store(*body.Free)
		log.Printf("dungeon ticket policy: free=%v", *body.Free)
	}
	return localgm.JSON(200, map[string]any{"ok": true, "free": dungeonTicketFree.Load()})
}

func (w *worldSession) dungeonTicketCosts(s *dungeon.Session) ([]catalog.DungeonEntryCost, map[uint32][]uint32, error) {
	costs, err := catalog.DungeonEntryCosts(s.Definition)
	if err != nil || len(costs) == 0 {
		return costs, nil, err
	}
	if w.loot == nil {
		return nil, nil, fmt.Errorf("副本门票物品目录不可用")
	}
	alternatives := make(map[uint32][]uint32, len(costs))
	for _, cost := range costs {
		if _, seen := alternatives[cost.Template]; seen {
			continue
		}
		ids, err := w.loot.Catalog.AlternativeMaterials(cost.Template)
		if err != nil {
			return nil, nil, err
		}
		alternatives[cost.Template] = ids
	}
	return costs, alternatives, nil
}

func (w *worldSession) checkDungeonTickets(ctx context.Context, s *dungeon.Session) error {
	if dungeonTicketFree.Load() {
		return nil
	}
	costs, alternatives, err := w.dungeonTicketCosts(s)
	if err != nil || len(costs) == 0 {
		return err
	}
	if w.store == nil || w.role.ID == 0 {
		return fmt.Errorf("门票校验服务不可用")
	}
	bag, err := inventory.ReadBag(w.role.State)
	if err != nil {
		return err
	}
	raw, err := w.store.AccountMaterials(ctx, w.account)
	if err != nil {
		return err
	}
	materials, err := inventory.ReadAccountMaterials(raw)
	if err != nil {
		return err
	}
	_, _, err = inventory.PayDungeonEntry(bag, materials, costs, alternatives, time.Now().Unix())
	return err
}

// A run pays only after all entry packets and gates have been prepared. The
// transaction rechecks current inventory, and its character+run key fences
// retries. Ordinary rooms do not call this function.
func (w *worldSession) chargeDungeonTickets(ctx context.Context, s *dungeon.Session) ([]outboundPacket, error) {
	if dungeonTicketFree.Load() {
		return nil, nil
	}
	costs, alternatives, err := w.dungeonTicketCosts(s)
	if err != nil || len(costs) == 0 {
		return nil, err
	}
	if w.store == nil || w.role.ID == 0 || s.RunID == "" {
		return nil, fmt.Errorf("门票扣除服务不可用")
	}
	var refresh []outboundPacket
	key := fmt.Sprintf("dungeon-entry:%d:%s", w.role.ID, s.RunID)
	saved, raw, _, applied, err := w.store.CommitAccountVault(ctx, w.account, w.role.ID, w.role.ConfigVersion, key, 16,
		func(current database.Character, raw json.RawMessage, vault database.AccountVaultState) (json.RawMessage, json.RawMessage, database.AccountVaultState, error) {
			bag, e := inventory.ReadBag(current.State)
			if e != nil {
				return nil, nil, vault, e
			}
			materials, e := inventory.ReadAccountMaterials(raw)
			if e != nil {
				return nil, nil, vault, e
			}
			paid, next, e := inventory.PayDungeonEntry(bag, materials, costs, alternatives, time.Now().Unix())
			if e != nil {
				return nil, nil, vault, e
			}
			state, e := inventory.SaveBag(current.State, paid)
			if e != nil {
				return nil, nil, vault, e
			}
			counts, e := next.Save()
			if e != nil {
				return nil, nil, vault, e
			}
			// Encode before commit so a malformed inventory cannot charge without an
			// update. Use slot deltas; full bag restore during retry can reset buffs.
			var rows [][protocol.CurrentItemRecordSize]byte
			for _, before := range bag.Items {
				after := protocol.EmptyOrdinaryItem(before.Slot)
				amount := uint32(0)
				for _, item := range paid.Items {
					if item.Slot == before.Slot {
						after = item.Row()
						amount = item.Amount
						break
					}
				}
				if amount != before.Amount {
					rows = append(rows, after)
				}
			}
			if len(rows) > 0 {
				p, e := protocol.InventoryUpdate(rows)
				if e != nil {
					return nil, nil, vault, e
				}
				refresh = append(refresh, outboundPacket{"dungeon_ticket_inventory", 0, 14, p})
			}
			updates, e := accountMaterialRefreshPackets(next, current, true)
			if e != nil {
				return nil, nil, vault, e
			}
			refresh = append(refresh, updates...)
			return state, counts, vault, nil
		})
	if err != nil {
		return nil, err
	}
	saved.WireID = w.role.WireID
	w.role = saved
	if !applied {
		materials, e := inventory.ReadAccountMaterials(raw)
		if e != nil {
			return nil, e
		}
		return accountMaterialRefreshPackets(materials, saved, false)
	}
	log.Printf("dungeon entry tickets committed: character=%d dungeon=%d run=%s costs=%v", saved.ID, s.Definition.ID, s.RunID, costs)
	return refresh, nil
}
