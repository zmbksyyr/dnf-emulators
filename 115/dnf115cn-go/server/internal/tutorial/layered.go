package tutorial

import (
	"crypto/rand"
	"dnflocal/internal/catalog"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"fmt"
)

// Exact55 CMD45: sender14512c4da marks direction4 at byte10, and
// 1462eb7a0 copies direction into the packed map descriptor at104.
// Captured3185 request954 uses same grid(1,0),flag1,direction4.
func (s *Session) changeLayer(b []byte) ([]Packet, error) {
	if !s.Active || !s.Loaded || s.Completed || len(b) != 128 || b[10] != 1 || b[104] != 4 || b[0] != s.Room.X || b[1] != s.Room.Y {
		return nil, fmt.Errorf("invalid same-cell layer transition")
	}
	var layers []catalog.Room
	var baseID uint32
	for _, r := range s.Dungeon.Rooms {
		if r.X == s.Room.X && r.Y == s.Room.Y {
			layers = r.LayerRooms
			baseID = r.ID
			break
		}
	}
	index := -1
	if s.Room.ID != baseID {
		for i, r := range layers {
			if r.ID == s.Room.ID {
				index = i
				break
			}
		}
		if index < 0 {
			return nil, fmt.Errorf("unknown active map layer")
		}
	}
	if index+1 >= len(layers) {
		return nil, fmt.Errorf("source layer definition absent")
	}
	// The source cinematic removes its actors before changing map. Reject an
	// unsolicited same-cell request while the source boss is still alive.
	for _, m := range s.Room.Monsters {
		if m.Rank == 3 && !s.Dead[uint16(4096+m.Row)] {
			return nil, fmt.Errorf("source layer boss not retired")
		}
	}
	next := layers[index+1]
	var seed uint32
	if e := binary.Read(rand.Reader, binary.LittleEndian, &seed); e != nil {
		return nil, e
	}
	payload := byte(2)
	if index < 0 {
		payload = 1
	}
	body, e := gamewire.StartMapState(next, seed, 1, payload)
	if e != nil {
		return nil, e
	}
	s.Room = next
	s.Dead = s.RoomDead[next.ID]
	s.Loaded = false
	s.BossTarget = 0
	s.BossCheckRequested = false
	return []Packet{{"source_layer_change_ack", 1, 45, []byte{1}}, {"source_layer_enter", 0, 29, body}}, nil
}
