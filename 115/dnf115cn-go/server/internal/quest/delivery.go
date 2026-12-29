package quest

import (
	"context"
	"dnflocal/internal/catalog"
	"fmt"
)

func (s *Session) deliveryReady(d catalog.QuestDefinition) ([]catalog.QuestMaterial, error) {
	materials, npc, e := catalog.QuestDelivery(d)
	if e != nil {
		return nil, e
	}
	if npc != 0 && !s.HasNPC(npc) {
		return nil, fmt.Errorf("delivery NPC %d not in current source area", npc)
	}
	items, e := s.Store.Items(context.Background(), s.Role.ID)
	if e != nil {
		return nil, e
	}
	totals := map[uint32]uint64{}
	for _, i := range items {
		if i.Space == 0 && i.Quantity > 0 {
			totals[i.Template] += uint64(i.Quantity)
		}
	}
	for _, m := range materials {
		if totals[m.Template] < uint64(m.Amount) {
			return nil, fmt.Errorf("delivery item %d insufficient", m.Template)
		}
	}
	return materials, nil
}
