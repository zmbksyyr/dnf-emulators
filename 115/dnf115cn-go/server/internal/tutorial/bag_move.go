package tutorial

import (
	"context"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"fmt"
)

func (s *Session) MoveBag(b []byte) ([]Packet, error) {
	if s.Store == nil || s.Gameplay == nil || s.Role <= 0 || s.Active && !s.Loaded || len(b) != 32 || b[0] != 0 || b[11] != 0 {
		return nil, fmt.Errorf("invalid bag move state/envelope")
	}
	if binary.LittleEndian.Uint32(b[18:]) != 0 || binary.LittleEndian.Uint32(b[22:]) != ^uint32(0) {
		return nil, fmt.Errorf("unsupported bag move option")
	}
	for _, v := range b[26:] {
		if v != 0 {
			return nil, fmt.Errorf("unknown bag move alignment")
		}
	}
	first, second := binary.LittleEndian.Uint16(b[1:]), binary.LittleEndian.Uint16(b[12:])
	id, other, quantity := binary.LittleEndian.Uint32(b[3:]), binary.LittleEndian.Uint32(b[14:]), binary.LittleEndian.Uint32(b[7:])
	result, e := s.Store.MoveBagSlots(context.Background(), s.Role, first, second, id, other, quantity, *s.Gameplay)
	if e != nil {
		return nil, e
	}
	ack := gamewire.ItemMoveAck(0, first, 0, second)
	// The request serializes the empty destination first. The ACK count is the
	// actual committed stack amount even when that first endpoint has item ID
	// zero and request amount zero (meaning the complete source stack). Sending
	// zero makes the client apply its one-item fallback and display quantity-1.
	binary.LittleEndian.PutUint32(ack[4:], result.Amount)
	// Current handler 1456d2500 applies this successful op19 incrementally via
	// 145f663f0. Replaying a full op13 immediately afterwards destroys and
	// rebuilds the same live item objects while the move handler still owns
	// them; the database remains correct but the visible stack drifts. Entry,
	// reconnect and explicit inventory bootstrap keep their full op13 pages.
	return []Packet{{"bag_move_ack", 1, 19, ack}}, nil
}
