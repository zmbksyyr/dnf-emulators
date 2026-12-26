package tutorial

import (
	"context"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"fmt"
)

func (s *Session) UnsealRandomOption(body []byte) ([]Packet, error) {
	if s.Store == nil || s.Gameplay == nil || s.RandomOptions == nil || s.Role <= 0 || len(body) != 8 {
		return nil, fmt.Errorf("random-option owner unavailable")
	}
	if binary.LittleEndian.Uint16(body[2:4]) != 0xffff {
		return nil, fmt.Errorf("unsupported random-option inventory manager")
	}
	for _, value := range body[4:] {
		if value != 0 {
			return nil, fmt.Errorf("unknown random-option request tail")
		}
	}
	slot := binary.LittleEndian.Uint16(body[:2])
	items, err := s.Store.Items(context.Background(), s.Role)
	if err != nil {
		return nil, err
	}
	var target *characters.Item
	for index := range items {
		if items[index].Space == 0 && items[index].Slot == slot && items[index].Quantity == 0 {
			target = &items[index]
			break
		}
	}
	if target == nil {
		return nil, fmt.Errorf("random-option target missing")
	}
	definition, ok := s.Gameplay.Items[target.Template]
	if !ok {
		return nil, fmt.Errorf("random-option target definition missing")
	}
	plan, err := s.RandomOptions.Resolve(definition)
	if err != nil {
		return nil, err
	}
	rolled, err := plan.Roll()
	if err != nil {
		return nil, err
	}
	options := make([]characters.RandomOptionData, len(rolled))
	for index := range rolled {
		options[index] = characters.RandomOptionData{Type: rolled[index].Type, Value1: rolled[index].Value1, Value2: rolled[index].Value2}
	}
	stored, balance, _, err := s.Store.UnsealRandomOptions(context.Background(), s.Role, slot, plan.Cost, s.RandomOptions.Source.Checksum+":"+definition.Source.SHA256, options)
	if err != nil {
		return nil, err
	}
	row := gamewire.StoredItemRecord(stored)
	return []Packet{
		{"random_option_item_updated", 0, 14, gamewire.ItemList(0, []gamewire.ItemRecord{row}, false)},
		{"random_option_gold_updated", 0, 14, gamewire.GoldStateUpdate(balance)},
		{"random_option_unseal_ack", 1, 393, []byte{1}},
	}, nil
}
