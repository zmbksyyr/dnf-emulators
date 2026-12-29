package gamewire

import (
	"dnflocal/internal/characters"
	"encoding/binary"
	"fmt"
	"sort"
)

// 56.5 actor_basic (NOTI2 mode0) carries the worn-equipment appearance list
// that the legacy 55.9 body carried after the name. The native reader at
// 0x14392ddc0 parses, at wire level:
//
//	u8 rowCount
//	repeat rowCount:
//	  u8  slot
//	  u32 template
//	  u32 extensionLength
//	  [extensionLength]u8 extension
//	  u8  flags
//	  u8  weaponFlag0
//	  u8  weaponFlag1
//	  [10]u8 options
//	  u32 appearance0
//	  u32 appearance1
//	  u32 appearance2
//	  u8  tailFlag
//
// The optional extension is present on every row. The 0x14392de86 call to
// 0x145047f10 with r8d=0x32 takes 0x145047f1f -> 0x1401c6570, which reads a
// u32 length and then copies that many bytes from the stream; ordinary stored
// gear has no extension, so its length is 0 and a row is 1+4+4+1+1+1+10+12+1
// = 35 bytes. The legacy 55.9 BasicWithEquipment already writes this 35-byte
// shape. Slot 0x0c (weapon) consumes the same bytes and only forwards the two
// already-read weapon flags to a setter; slot 9 may consume one additional
// length-prefixed block only when appearance0 is non-zero. Accessory slots
// such as 10/11/19 use the ordinary 35-byte layout with zero extension.
const (
	actorBasic565EquipmentRowSize = 35
	actorBasic565MaxEquipmentRows = 64
)

// AttachActorBasic565Equipment returns a copy of a base 56.5 actor_basic body
// with the role's persisted space-3 items written as appearance rows.
func AttachActorBasic565Equipment(base []byte, items []characters.Item) ([]byte, error) {
	if !IsEntry565ActorBasic(base) {
		return nil, fmt.Errorf("actor_basic565 equipment: invalid base envelope")
	}
	if len(base) != actorBasic565Len {
		return nil, fmt.Errorf("actor_basic565 equipment: expected unpopulated base len=%d, got %d", actorBasic565Len, len(base))
	}
	if base[0] != 0 || binary.LittleEndian.Uint16(base[1:3]) != 1 {
		return nil, fmt.Errorf("actor_basic565 equipment: unexpected mode")
	}
	worn := make([]characters.Item, 0, len(items))
	for _, item := range items {
		if item.Space != 3 {
			continue
		}
		worn = append(worn, item)
	}
	if len(worn) > actorBasic565MaxEquipmentRows {
		return nil, fmt.Errorf("actor_basic565 equipment: %d worn rows exceeds %d", len(worn), actorBasic565MaxEquipmentRows)
	}
	sort.Slice(worn, func(i, j int) bool { return worn[i].Slot < worn[j].Slot })

	// Layout from the native reader run: @185 u32 name length, @189 name bytes,
	// then profession/growth/level (3 bytes), three zero bytes, and the u8 worn
	// row count at 195+nameLen+6? Precisely 185+4+nameLen+6 = 195+nameLen.
	nameLen := int(binary.LittleEndian.Uint32(base[185:189]))
	countPos := 185 + 4 + nameLen + 6
	if countPos < 0 || countPos >= len(base) {
		return nil, fmt.Errorf("actor_basic565 equipment: name length %d puts row count outside body", nameLen)
	}
	if base[countPos] != 0 {
		return nil, fmt.Errorf("actor_basic565 equipment: base row count is %d, expected zero", base[countPos])
	}
	rows := make([]byte, 0, len(worn)*actorBasic565EquipmentRowSize)
	seen := make(map[uint16]bool, len(worn))
	for _, item := range worn {
		if item.Slot > 255 {
			return nil, fmt.Errorf("actor_basic565 equipment: slot %d exceeds u8", item.Slot)
		}
		if item.Template == 0 || item.Template == ^uint32(0) {
			return nil, fmt.Errorf("actor_basic565 equipment: invalid template %d at slot %d", item.Template, item.Slot)
		}
		if seen[item.Slot] {
			return nil, fmt.Errorf("actor_basic565 equipment: duplicate worn slot %d", item.Slot)
		}
		seen[item.Slot] = true
		var row [actorBasic565EquipmentRowSize]byte
		row[0] = byte(item.Slot)
		binary.LittleEndian.PutUint32(row[1:5], item.Template)
		rows = append(rows, row[:]...)
	}
	out := make([]byte, 0, len(base)+len(rows))
	out = append(out, base[:countPos]...)
	out = append(out, byte(len(worn)))
	out = append(out, rows...)
	out = append(out, base[countPos+1:]...)
	return out, nil
}

// UserInfoBasic565WithEquipment builds the structural profile then attaches
// the worn appearance list. With no worn items it is byte-identical to
// UserInfoBasic565.
func UserInfoBasic565WithEquipment(actor uint16, name string, profession, growth, level byte, items []characters.Item) ([]byte, error) {
	base, err := UserInfoBasic565(actor, name, profession, growth, level)
	if err != nil {
		return nil, err
	}
	return AttachActorBasic565Equipment(base, items)
}
