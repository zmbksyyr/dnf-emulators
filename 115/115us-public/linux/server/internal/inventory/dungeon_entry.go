package inventory

import (
	"dfolan/internal/catalog"
	"dfolan/internal/game/protocol"
	"fmt"
)

type DungeonEntryTicketsMissing struct {
	Template, Required, Available uint32
}

func (e DungeonEntryTicketsMissing) Error() string {
	return fmt.Sprintf("副本门票不足：物品 %d 需要 %d，当前可用 %d", e.Template, e.Required, e.Available)
}

// PayDungeonEntry works on copies: any missing material rejects the whole bill.
// Expired stacks cannot authorize entry. Account-shared materials use the same
// account inventory as skill/shop payments; personal vaults are not searched.
func PayDungeonEntry(b Bag, m AccountMaterials, costs []catalog.DungeonEntryCost, alternatives map[uint32][]uint32, now int64) (Bag, AccountMaterials, error) {
	originalBag, originalMaterials := b, m
	b.Items = append([]BagItem(nil), b.Items...)
	for _, cost := range costs {
		if cost.Template == 0 || cost.Count == 0 {
			return originalBag, originalMaterials, fmt.Errorf("invalid entry cost")
		}
		remaining := cost.Count
		for _, template := range append([]uint32{cost.Template}, alternatives[cost.Template]...) {
			for i := range b.Items {
				item := &b.Items[i]
				if item.Template != template || protocol.StoredItemExpired(item.ExpireTime, now) {
					continue
				}
				take := min(remaining, item.Amount)
				remaining -= take
				if cost.Consume {
					item.Amount -= take
				}
			}
			if take := min(remaining, m.Count(template)); take > 0 {
				remaining -= take
				if cost.Consume {
					var err error
					m, _, err = m.Spend(template, take)
					if err != nil {
						return originalBag, originalMaterials, err
					}
				}
			}
			if remaining == 0 {
				break
			}
		}
		if remaining > 0 {
			return originalBag, originalMaterials, DungeonEntryTicketsMissing{cost.Template, cost.Count, cost.Count - remaining}
		}
	}
	kept := b.Items[:0]
	for _, item := range b.Items {
		if item.Amount > 0 {
			kept = append(kept, item)
		}
	}
	b.Items = kept
	return b, m, nil
}
