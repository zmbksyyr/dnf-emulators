package tutorial

import (
	"context"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"fmt"
)

func (s *Session) TutorialFlag(p []byte) ([]Packet, error) {
	flag, enabled, err := characters.DecodeTutorialFlag(p)
	if err != nil {
		return nil, err
	}
	if !enabled {
		return nil, nil
	}
	stage := uint32(flag)
	r, ok := s.Gameplay.TutorialRewards[stage]
	if !ok {
		return nil, nil
	}
	if !s.Active || !s.Loaded || s.Normal {
		return nil, fmt.Errorf("tutorial reward outside tutorial")
	}
	allowed := false
	for _, v := range s.Gameplay.RoomRewards[s.Room.ID] {
		if v == stage {
			allowed = true
		}
	}
	if !allowed {
		return nil, fmt.Errorf("tutorial reward absent from this map action")
	}
	def := s.Gameplay.Items[r.Item]
	item, e := s.Store.TutorialReward(context.Background(), s.Role, s.Gameplay.Source.Checksum, stage, r.Item, r.Amount, def.StackLimit)
	if e != nil {
		return nil, e
	}
	if item.Quantity == 0 {
		return nil, nil // reward was already claimed and consumed
	}
	return []Packet{{"source_tutorial_medicine", 0, 14, gamewire.ItemList(0, []gamewire.ItemRecord{gamewire.StoredItemRecord(item)}, false)}}, nil
}

// Current CN success reader1456f18a0 consumes slot16,list8,instance32,item32.
// Its success path applies the retained PVF item effect on the native actor.
func (s *Session) UseStackable(p []byte) ([]Packet, error) {
	if s.Store == nil || s.Gameplay == nil || s.Role == 0 || s.Active && !s.Loaded || len(p) != 16 || p[15] != 0 || p[2] != 0 {
		return nil, fmt.Errorf("invalid consumable request")
	}
	slot := binary.LittleEndian.Uint16(p)
	id := binary.LittleEndian.Uint32(p[7:])
	def, ok := s.Gameplay.Items[id]
	if !ok || !def.Stackable || def.Kind != "[waste]" {
		return nil, fmt.Errorf("unresolved consumable")
	}
	item, e := s.Store.ConsumeStackable(context.Background(), s.Role, slot, id)
	if e != nil {
		return nil, e
	}
	ack := append([]byte{1}, p[:11]...)
	row := gamewire.StoredItemRecord(item)
	if item.Quantity == 0 {
		row = gamewire.EmptyItemRecord(item.Slot)
	}
	return []Packet{{"consumable_used", 1, 44, ack}, {"consumable_quantity", 0, 14, gamewire.ItemList(0, []gamewire.ItemRecord{row}, false)}}, nil
}
