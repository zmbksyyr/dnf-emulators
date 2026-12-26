package main

import (
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"encoding/binary"
	"fmt"
)

// avatarVisualRefreshPackets updates both native owners after a committed
// wear/remove/swap. Mode1's GetPacket_EquipmentInfo owns inventory objects;
// mode0 additionally decodes the 35-byte appearance rows into charinfo+2c
// (145a8e4d8), copies them through 1463536b0, and applies them to the live
// actor at 145a941cb. Repeating mode1 alone leaves that appearance table old.
//
// Build all packets before emitting any. On this exact local-owner route,
// 145a8b350 returns the existing actor when present (145a8b36b -> 145a8b41c);
// this is not a town placement or camera reset. Follow with full mode1 and
// NOTI14 so the visible model and every body slot use the same saved items.
func avatarVisualRefreshPackets(role characters.Role, items []characters.Item, entry []byte, trees [2][]gamewire.Skill, xp uint64) ([]entryPacket, error) {
	detail, err := equipmentDetailBody(entry, role.ID, items, trees, xp)
	if err != nil {
		return nil, err
	}
	if gamewire.IsEntry565ActorDetail(entry) {
		// 56.5: the captured 178-byte actor_basic blob is still unmapped, so
		// the legacy appearance splice stays quarantined. The proven 56.5
		// body snapshot is followed by the same space-3 NOTI14 delivery used
		// by committed equipment moves.
		return []entryPacket{
			{"avatar_body_refreshed", 0, 2, detail},
			{"avatar_worn_registered", 0, 14, gamewire.SpaceItemUpdate(3, spaceRowsFor(items, 3))},
		}, nil
	}
	basic, err := gamewire.UserInfoBasic(uint16(role.ID), role.Name, role.Profession, role.Growth, role.Level, role.Mode)
	if err != nil {
		return nil, err
	}
	basic, err = gamewire.BasicWithEquipment(basic, role.Name, items)
	if err != nil {
		return nil, err
	}
	return []entryPacket{
		{"avatar_appearance_refreshed", 0, 2, basic},
		{"avatar_body_refreshed", 0, 2, detail},
		{"avatar_worn_registered", 0, 14, gamewire.SpaceItemUpdate(3, spaceRowsFor(items, 3))},
	}, nil
}

// equipmentDetailBody builds a complete worn-state snapshot, never an avatar-
// only delta. CN 145716cd0..145716e95 clears every body slot absent from this
// section. The stats block stays byte-for-byte equal to the accepted entry
// block; legacy 55.9 uses current XP/skill trees, while 56.5 publishes current
// XP and the complete worn section over its accepted base template.
func equipmentDetailBody(entry []byte, role int64, items []characters.Item, trees [2][]gamewire.Skill, xp uint64) ([]byte, error) {
	if role <= 0 || role >= 65535 {
		return nil, fmt.Errorf("invalid cached actor detail role %d", role)
	}
	is565 := gamewire.IsEntry565ActorDetail(entry)
	if !is565 && (len(entry) < actorDetailEquipmentOffset+actorDetailEquipmentEmpty || entry[0] != 1 ||
		binary.LittleEndian.Uint16(entry[257:259]) != uint16(role) ||
		binary.LittleEndian.Uint32(entry[267:271]) != 91) {
		return nil, fmt.Errorf("invalid cached actor detail envelope for role %d", role)
	}
	for _, item := range items {
		if item.Space != 3 {
			continue
		}
		if itemByTemplate == nil {
			return nil, fmt.Errorf("equipment catalog is not initialized")
		}
		definition, known := itemByTemplate(item.Template)
		if !known || definition.Stackable {
			return nil, fmt.Errorf("worn template %d has no sourced equipment definition", item.Template)
		}
	}
	if is565 {
		// 56.5 keeps the accepted 252-byte state and 87-byte combat block,
		// publishes current XP at nested 254:262, and rebuilds the full worn
		// section at nested 354. Legacy actors continue through the original
		// 55.9 builder below.
		return gamewire.RefreshActorDetail565(entry, uint16(role), xp, spaceRowsFor(items, 3), trees)
	}
	section, err := gamewire.EquipmentDetailSection(spaceRowsFor(items, 3))
	if err != nil {
		return nil, err
	}
	body, err := gamewire.UserInfoAddition(uint16(role), entry[271:362], trees)
	if err != nil {
		return nil, err
	}
	// Preserve the accepted header and source-backed stats, not the old skills.
	copy(body[:actorDetailEquipmentOffset], entry[:actorDetailEquipmentOffset])
	binary.LittleEndian.PutUint64(body[259:267], xp)
	out := make([]byte, 0, len(body)-actorDetailEquipmentEmpty+len(section))
	out = append(out, body[:actorDetailEquipmentOffset]...)
	out = append(out, section...)
	out = append(out, body[actorDetailEquipmentOffset+actorDetailEquipmentEmpty:]...)
	return out, nil
}
