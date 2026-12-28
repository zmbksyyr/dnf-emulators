package inventory

import (
	"encoding/json"
	"fmt"
	"math"
	"strings"
)

// ShopVaults is an owned transaction snapshot, never a session-side cache.
// Enabled follows character option 152 (native counter 145ad9bc0).
type ShopVaults struct {
	Enabled  bool
	Personal [2]VaultState
	Shared   AccountVaultState
}

// payShopMaterials allocates each cost against the remainder of earlier costs.
// This prevents overlapping alternatives or repeated costs spending one stack
// twice. All failure paths return the original inputs, including slice/map data.
func payShopMaterials(b Bag, m AccountMaterials, vaults ShopVaults, costs []MaterialCost, alternatives map[uint32][]uint32, count uint32) (Bag, AccountMaterials, ShopVaults, error) {
	originalBag, originalMaterials, originalVaults := b, m, vaults
	fail := func(err error) (Bag, AccountMaterials, ShopVaults, error) {
		return originalBag, originalMaterials, originalVaults, err
	}
	if count == 0 {
		return fail(fmt.Errorf("invalid shop purchase quantity"))
	}
	b.Items = append([]BagItem(nil), b.Items...)
	for _, cost := range costs {
		total := uint64(cost.Count) * uint64(count)
		if total > math.MaxUint32 {
			return fail(fmt.Errorf("shop material quantity overflow"))
		}
		remaining := uint32(total)
		if cost.Template == 0 {
			take := min(remaining, b.Gold)
			b.Gold -= take
			remaining -= take
			if vaults.Enabled {
				take = min(remaining, vaults.Shared.Gold)
				vaults.Shared.Gold -= take
				remaining -= take
			}
		} else {
			for _, template := range append([]uint32{cost.Template}, alternatives[cost.Template]...) {
				for i := range b.Items {
					if b.Items[i].Template == template {
						take := min(remaining, b.Items[i].Amount)
						b.Items[i].Amount -= take
						remaining -= take
					}
				}
				if take := min(remaining, m.Count(template)); take > 0 {
					var err error
					m, _, err = m.Spend(template, take)
					if err != nil {
						return fail(err)
					}
					remaining -= take
				}
				if vaults.Enabled && remaining > 0 {
					var err error
					for i := range vaults.Personal {
						vaults.Personal[i].Items, remaining, err = spendTruthVault(vaults.Personal[i].Items, template, remaining)
						if err != nil {
							return fail(err)
						}
					}
					vaults.Shared.Items, remaining, err = spendTruthVault(vaults.Shared.Items, template, remaining)
					if err != nil {
						return fail(err)
					}
				}
				if remaining == 0 {
					break
				}
			}
		}
		if remaining != 0 {
			return fail(fmt.Errorf("need %d of item %d to pay, have %d", total, cost.Template, uint32(total)-remaining))
		}
	}
	kept := b.Items[:0]
	for _, item := range b.Items {
		if item.Amount > 0 {
			kept = append(kept, item)
		}
	}
	b.Items = kept
	return b, m, vaults, nil
}

// Preserve unrelated inventory fields and opaque properties of surviving rows.
// A consumed slot reused by the new purchase must not inherit its old metadata.
func saveShopBag(raw json.RawMessage, bag Bag) (json.RawMessage, error) {
	encoded, err := SaveBag(raw, bag)
	if err != nil {
		return nil, err
	}
	var before, after map[string]json.RawMessage
	if json.Unmarshal(raw, &before) != nil || json.Unmarshal(encoded, &after) != nil {
		return nil, fmt.Errorf("invalid shop character document")
	}
	var oldInventory, nextInventory map[string]json.RawMessage
	if v := before["inventory"]; len(v) > 0 {
		if err = json.Unmarshal(v, &oldInventory); err != nil {
			return nil, err
		}
	}
	if err = json.Unmarshal(after["inventory"], &nextInventory); err != nil {
		return nil, err
	}
	for key, value := range oldInventory {
		if !strings.EqualFold(key, "items") && !strings.EqualFold(key, "gold") {
			nextInventory[key] = value
		}
	}
	var oldRows []json.RawMessage
	if v := oldInventory["items"]; len(v) > 0 {
		if err = json.Unmarshal(v, &oldRows); err != nil {
			return nil, err
		}
	}
	oldBySlot := map[uint16]json.RawMessage{}
	for _, row := range oldRows {
		var item BagItem
		if err = json.Unmarshal(row, &item); err != nil {
			return nil, err
		}
		if _, exists := oldBySlot[item.Slot]; exists {
			return nil, fmt.Errorf("duplicate shop bag slot")
		}
		oldBySlot[item.Slot] = row
	}
	rows := make([]json.RawMessage, 0, len(bag.Items))
	for _, item := range bag.Items {
		var prior BagItem
		old := oldBySlot[item.Slot]
		row, err := json.Marshal(item)
		if err != nil {
			return nil, err
		}
		if len(old) > 0 && json.Unmarshal(old, &prior) == nil && prior.Template == item.Template {
			var fields map[string]json.RawMessage
			if err = json.Unmarshal(old, &fields); err != nil {
				return nil, err
			}
			for key := range fields {
				if strings.EqualFold(key, "amount") {
					delete(fields, key)
				}
			}
			fields["Amount"], _ = json.Marshal(item.Amount)
			row, err = json.Marshal(fields)
			if err != nil {
				return nil, err
			}
		}
		rows = append(rows, row)
	}
	nextInventory["items"], err = json.Marshal(rows)
	if err != nil {
		return nil, err
	}
	after["inventory"], err = json.Marshal(nextInventory)
	if err != nil {
		return nil, err
	}
	return json.Marshal(after)
}
