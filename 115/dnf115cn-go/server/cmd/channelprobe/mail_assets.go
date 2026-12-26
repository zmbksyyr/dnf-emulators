package main

import (
	"context"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"fmt"
)

func mailAssets(request gamewire.MailSend) (characters.MailAssets, uint32, error) {
	assets := characters.MailAssets{Gold: request.Gold}
	if request.Special != 0 || request.Global != 0 || len(request.Items) > 1 {
		return assets, 0, fmt.Errorf("special/cross-server/multi-attachment mail unsupported")
	}
	// Current55 composer: base100, attachment1000, gold5%% capped10000.
	// Only zero-price tradable stacks here: equipment vt+190 price is not yet
	// fully modelled, so nonzero-value attachments remain rejected.
	fee := uint64(100)
	surcharge := uint64(request.Gold) / 20
	if surcharge > 10000 {
		surcharge = 10000
	}
	fee += surcharge
	for _, a := range request.Items {
		if a.Space != 0 || a.Count == 0 || itemByTemplate == nil {
			return assets, 0, fmt.Errorf("invalid mail item")
		}
		def, ok := itemByTemplate(a.Template)
		if !ok || !def.Stackable || def.Source.SHA256 == "" {
			return assets, 0, fmt.Errorf("mail attachment needs complete stackable PVF evidence")
		}
		tradable, freePrice := false, false
		for i, t := range def.Source.Cells {
			if i+1 >= len(def.Source.Cells) {
				continue
			}
			v := def.Source.Cells[i+1]
			if t.Text == "[attach type]" {
				tradable = v.Text == "[trade]"
			}
			if t.Text == "[price]" {
				freePrice = v.Type == 0 && v.Value == 0
			}
			if t.Text == "[expiration date]" {
				return assets, 0, fmt.Errorf("expiring attachment unsupported")
			}
		}
		if !tradable || !freePrice {
			return assets, 0, fmt.Errorf("attachment trade/postage semantics not verified")
		}
		lo, hi, ok := characters.StackableSlotRange(def.Kind)
		if !ok || a.Slot < lo || a.Slot > hi {
			return assets, 0, fmt.Errorf("attachment wrong page")
		}
		a.Kind = def.Kind
		a.StackLimit = def.StackLimit
		assets.Items = append(assets.Items, a)
		fee += 1000
	}
	return assets, uint32(fee), nil
}
func mailInventory(ctx context.Context, s *characters.Store, role int64) (entryPacket, error) {
	items, e := s.Items(ctx, role)
	if e != nil {
		return entryPacket{}, e
	}
	gold, e := s.Gold(ctx, role)
	if e != nil {
		return entryPacket{}, e
	}
	return entryPacket{"mail_inventory_restored", 0, 13, gamewire.MainInventorySnapshot(items, gold)}, nil
}
