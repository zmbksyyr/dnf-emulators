package tutorial

import (
	"context"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"fmt"
)

func (s *Session) MoveEquipment(b []byte) ([]Packet, error) {
	if len(b) == 32 && b[0] == 0 && b[11] == 0 {
		return s.MoveBag(b)
	}
	if s.Store == nil || s.Gameplay == nil || len(b) != 32 {
		return nil, fmt.Errorf("unsupported equipment move envelope")
	}
	from, to := b[0], b[11]
	src, dst := binary.LittleEndian.Uint16(b[1:]), binary.LittleEndian.Uint16(b[12:])
	id := binary.LittleEndian.Uint32(b[3:])
	destinationID := binary.LittleEndian.Uint32(b[14:])
	ack := gamewire.ItemMoveAck(from, src, to, dst)
	// Real CN right-click unequip capture orders the empty bag slot first
	// and the worn item second. Normalize storage direction, retain ACK order.
	if from == 0 && to == 3 && id == 0 && destinationID != 0 {
		from, to, src, dst, id, destinationID = to, from, dst, src, destinationID, 0
	}
	wearing := from == 0 && to == 3 && src >= 9 && src <= 64
	removing := from == 3 && to == 0 && dst >= 9 && dst <= 64
	if (!wearing && !removing) || binary.LittleEndian.Uint32(b[7:]) > 1 || binary.LittleEndian.Uint32(b[18:]) != 0 || binary.LittleEndian.Uint32(b[22:]) != 0xffffffff {
		return nil, fmt.Errorf("unsupported source equipment move")
	}
	for _, v := range b[26:] {
		if v != 0 {
			return nil, fmt.Errorf("unknown equipment move flags")
		}
	}
	item, ok := s.Gameplay.Items[id]
	if !ok {
		return nil, fmt.Errorf("equipment absent from source catalog")
	}
	// This slice supports the source teaching accessory. Other equipment
	// slots use the same durable owner, with slot/type validation added per type.
	body, known := characters.BodySlots[item.Kind]
	if item.Stackable || !known || wearing && dst != body || removing && src != body {
		return nil, fmt.Errorf("source item does not fit body slot")
	}
	if destinationID != 0 {
		destination, ok := s.Gameplay.Items[destinationID]
		if !ok || destination.Stackable {
			return nil, fmt.Errorf("destination equipment absent from source catalog")
		}
		destinationBody, known := characters.BodySlots[destination.Kind]
		if !known || wearing && destinationBody != dst || removing && destinationBody != src {
			return nil, fmt.Errorf("destination item does not fit exchanged body slot")
		}
	}
	result, e := s.Store.SwapEquipmentSlots(context.Background(), s.Role, from, src, to, dst, id, destinationID)
	if e != nil {
		return nil, e
	}
	sourceRow := gamewire.EmptyItemRecord(src)
	if result.DestinationHad {
		sourceRow = gamewire.EquipmentRecord(result.DestinationMoved.Slot, result.DestinationMoved.Template, result.DestinationMoved.Durability)
	}
	destinationRow := gamewire.EquipmentRecord(result.SourceMoved.Slot, result.SourceMoved.Template, result.SourceMoved.Durability)
	return []Packet{{"tutorial_equipment_move_ack", 1, 19, ack}, {"equipment_source_updated", 0, 14, gamewire.ItemList(from, []gamewire.ItemRecord{sourceRow}, false)}, {"equipment_destination_updated", 0, 14, gamewire.ItemList(to, []gamewire.ItemRecord{destinationRow}, false)}}, nil
}
