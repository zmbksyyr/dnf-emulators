package tutorial

import (
	"context"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"encoding/hex"
	"fmt"
)

func (s *Session) DiscardGold(body []byte) ([]Packet, error) {
	if s.Store == nil || !s.Active || !s.Loaded || len(body) != 16 {
		return nil, fmt.Errorf("gold discard without loaded dungeon")
	}
	for _, value := range body[12:] {
		if value != 0 {
			return nil, fmt.Errorf("unknown gold discard alignment")
		}
	}
	x, y := binary.LittleEndian.Uint16(body), binary.LittleEndian.Uint16(body[2:])
	list := body[4]
	slot := binary.LittleEndian.Uint16(body[5:])
	amount := binary.LittleEndian.Uint32(body[7:])
	mode := body[11]
	if list != 0 || slot != 0 || amount == 0 || mode != 0 {
		return nil, fmt.Errorf("unsupported dungeon discard item")
	}
	key := hex.EncodeToString(body[:12])
	if key == s.LastDiscardRequest && len(s.LastDiscardPackets) > 0 {
		return append([]Packet(nil), s.LastDiscardPackets...), nil
	}
	object, sceneSlot, err := s.allocateSceneDrop()
	if err != nil {
		return nil, err
	}
	balance, err := s.Store.DiscardGold(context.Background(), s.Role, fmt.Sprintf("gold-discard:%s:%d", s.Run, object), amount)
	if err != nil {
		return nil, err
	}
	if s.Drops == nil {
		s.Drops = map[uint32]Drop{}
	}
	s.Drops[object] = Drop{Map: s.Room.ID, Gold: amount, SceneSlot: sceneSlot}
	packets := []Packet{
		{"gold_discard_scene", 0, 40, gamewire.GoldDiscardScene(s.Actor, x, y, object, sceneSlot, amount)},
		{"gold_discard_ack", 1, 47, gamewire.GoldDiscardAck(amount)},
		{"gold_discard_wallet", 0, 14, gamewire.GoldStateUpdate(balance)},
	}
	s.LastDiscardRequest = key
	s.LastDiscardPackets = append([]Packet(nil), packets...)
	return packets, nil
}
