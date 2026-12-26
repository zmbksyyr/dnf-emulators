package gamewire

import (
	"dnflocal/internal/characters"
	"encoding/binary"
	"fmt"
)

// CN 145717cb0 -> PB 1401faa10/1401fcba0: level tag2, flag3, packed IDs4.
func AvailableQuests(level byte, ids []uint32) []byte {
	p := binary.AppendUvarint([]byte{16}, uint64(level))
	p = append(p, 24, 0)
	var packed []byte
	for _, id := range ids {
		packed = binary.AppendUvarint(packed, uint64(id))
	}
	if len(packed) > 0 {
		p = binary.AppendUvarint(append(p, 34), uint64(len(packed)))
		p = append(p, packed...)
	}
	return append(binary.LittleEndian.AppendUint32(nil, uint32(len(p))), p...)
}

// CN 145735780 reads u16 rows and two empty extension counts.
func QuestTriggers(qs []characters.QuestState) []byte {
	var rows []byte
	var n uint16
	for _, q := range qs {
		if q.Status == "accepted" {
			n++
			rows = binary.LittleEndian.AppendUint32(binary.LittleEndian.AppendUint16(rows, q.ID), q.Remaining)
		}
	}
	p := append(binary.LittleEndian.AppendUint16(nil, n), rows...)
	return append(p, make([]byte, 8)...)
}
func CompletedQuests(qs []characters.QuestState) []byte {
	var rows []byte
	var n uint32
	for _, q := range qs {
		if q.Status == "completed" {
			n++
			rows = binary.LittleEndian.AppendUint32(rows, uint32(q.ID))
		}
	}
	return append(binary.LittleEndian.AppendUint32(nil, n), rows...)
}
func QuestID(id uint16, p []byte) (uint16, error) {
	size := 4
	if id == 34 {
		size = 10
	}
	// Native sender1455e9d90: u16 cmd,u16 quest,u32 trigger reason,
	// optional u8 selector (reason 0x10/0x20/0x40),u8 zero.
	// This is not padding. Reason 0 is also emitted by141dc8c0a.
	if id == 33 && len(p) >= 9 {
		reason := binary.LittleEndian.Uint32(p[4:8])
		switch reason {
		case 0:
			size = 9
		case 0x10, 0x20, 0x40:
			size = 10
			if len(p) < size || p[8] != 0 {
				return 0, fmt.Errorf("unsupported quest trigger selector")
			}
		default:
			return 0, fmt.Errorf("unsupported quest trigger reason %x", reason)
		}
		if p[size-1] != 0 {
			return 0, fmt.Errorf("unknown quest trigger tail")
		}
	}
	if len(p) < size || len(p) > 16 || binary.LittleEndian.Uint16(p) != id {
		return 0, fmt.Errorf("invalid quest command envelope")
	}
	for _, v := range p[size:] {
		if v != 0 {
			return 0, fmt.Errorf("unknown quest padding")
		}
	}
	if id == 34 && binary.LittleEndian.Uint16(p[8:]) != 65535 {
		return 0, fmt.Errorf("unknown CN quest option")
	}
	q := binary.LittleEndian.Uint16(p[2:])
	if q == 0 || q >= 40000 {
		return 0, fmt.Errorf("invalid quest identity")
	}
	return q, nil
}
func QuestAccepted(q uint16, n uint32) []byte {
	return append(binary.LittleEndian.AppendUint32(binary.LittleEndian.AppendUint16([]byte{1}, q), n), 0)
}
func QuestFinished(q uint16, xp uint32, items ...characters.Item) []byte {
	p := append(binary.LittleEndian.AppendUint16([]byte{1}, q), 0)
	p = binary.LittleEndian.AppendUint32(p, xp)
	p = append(p, 0, 0, byte(len(items))) // consumed count, ordinary chain, inserted count
	for _, item := range items {
		row := StoredItemRecord(item)
		countOrSeed := item.Quantity
		if countOrSeed == 0 {
			countOrSeed = 1
		}
		p = binary.LittleEndian.AppendUint16(p, item.Slot)
		p = binary.LittleEndian.AppendUint32(p, item.Template)
		p = binary.LittleEndian.AppendUint32(p, countOrSeed)
		p = append(p, row[0x0a])
		p = binary.LittleEndian.AppendUint16(p, binary.LittleEndian.Uint16(row[0x0b:0x0d]))
		p = binary.LittleEndian.AppendUint32(p, binary.LittleEndian.Uint32(row[0x0e:0x12]))
		p = append(p, row[0x12], row[0x13])
	}
	return p
}
