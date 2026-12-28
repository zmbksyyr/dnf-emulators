package main

import (
	"context"
	"dfolan/internal/catalog"
	"dfolan/internal/database"
	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
	"dfolan/internal/workflow"
	"fmt"
	"log"
)

func primerCollectionEntryPayload(role database.Character, rules *catalog.PrimerCollectionRules) ([]byte, error) {
	if rules == nil {
		return nil, nil
	}
	collection, err := inventory.ReadPrimerCollection(role.State)
	if err != nil {
		return nil, err
	}
	if err = collection.Validate(rules); err != nil {
		return nil, err
	}
	rows := make([]protocol.PrimerPieceCount, 0, len(rules.Groups))
	for _, group := range rules.Groups {
		rows = append(rows, protocol.PrimerPieceCount{Piece: group.Piece, Count: collection.Counts[group.Piece]})
	}
	return protocol.PrimerCollectionSnapshot(rows)
}

func (w *worldSession) primerCollectionPackets(ctx context.Context, opcode uint16, body []byte, event func(map[string]any)) ([]outboundPacket, error) {
	failure := []outboundPacket{{"primer_collection_rejected", 1, opcode, protocol.PrimerCollectionFailure()}}
	if w == nil || w.items == nil || w.store == nil || w.role.ID == 0 {
		return failure, fmt.Errorf("primer collection service unavailable")
	}
	if w.activeDungeon != nil {
		return failure, fmt.Errorf("primer collection operation unavailable in dungeon")
	}
	var action inventory.PrimerCollectionAction
	switch opcode {
	case protocol.PrimerCraftOpcode:
		r, err := protocol.DecodePrimerCraft(body)
		if err != nil {
			return failure, err
		}
		if r.Template == 0 {
			return failure, fmt.Errorf("invalid craft target")
		}
		action = inventory.PrimerCollectionAction{Template: r.Template, Option: r.Option}
	case protocol.PrimerExchangeOpcode:
		r, err := protocol.DecodePrimerExchange(body)
		if err != nil {
			return failure, err
		}
		action = inventory.PrimerCollectionAction{From: r.From, To: r.To, Batches: r.Batches, Option: r.Option}
	default:
		return nil, fmt.Errorf("unsupported primer collection command")
	}
	// Refuse mutations when the current script cannot be represented by this
	// client's fixed snapshot; never commit a reward the UI cannot restore.
	if _, err := primerCollectionEntryPayload(w.role, w.items.PrimerCollection); err != nil {
		return failure, err
	}
	saved, applied, err := (&workflow.ItemService{Store: w.store, Items: w.items}).PrimerCollection(ctx, w.role, action)
	if err != nil {
		return failure, err
	}
	w.role = saved
	if event != nil {
		event(map[string]any{"kind": "primer_collection_committed", "id": opcode, "character_id": saved.ID, "action": action, "applied": applied})
	}
	// Once committed, refresh failures are logged; they must not turn a paid
	// operation into a failure ACK or encourage another charge.
	var plan []outboundPacket
	if bag, err := inventory.ReadBag(saved.State); err == nil {
		if payload, err := protocol.InventoryRestore(bag.Rows(), bag.Expansion); err == nil {
			plan = append(plan, outboundPacket{"primer_collection_inventory", 0, 13, payload})
		} else {
			log.Printf("primer collection inventory refresh: %v", err)
		}
	}
	if raw, err := w.store.AccountMaterials(ctx, saved.AccountID); err == nil {
		if account, err := inventory.ReadAccountMaterials(raw); err == nil {
			if refresh, err := accountMaterialRefreshPackets(account, saved, false); err == nil {
				plan = refresh
			} else {
				log.Printf("primer collection materials refresh: %v", err)
			}
		} else {
			log.Printf("primer collection materials decode: %v", err)
		}
	} else {
		log.Printf("primer collection materials load: %v", err)
	}
	// A snapshot is authoritative on replay too; no receipt-dependent refresh.
	if vault, err := w.store.LoadAccountVault(ctx, w.account, saved.ID); err == nil {
		if refresh, err := w.accountVaultGoldPackets(saved, vault); err == nil {
			plan = append(plan, refresh...)
		} else {
			log.Printf("primer collection vault refresh: %v", err)
		}
	} else {
		log.Printf("primer collection vault load: %v", err)
	}
	if payload, err := primerCollectionEntryPayload(saved, w.items.PrimerCollection); err == nil {
		plan = append(plan, outboundPacket{"primer_collection_restored", 0, protocol.PrimerCollectionOpcode, payload})
	} else {
		log.Printf("primer collection refresh after commit: %v", err)
	}
	plan = append(plan, outboundPacket{"primer_collection_success", 1, opcode, protocol.PrimerCollectionSuccess()})
	return plan, nil
}
