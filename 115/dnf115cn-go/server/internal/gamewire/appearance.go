package gamewire

import (
	"dnflocal/internal/characters"
	"encoding/binary"
	"fmt"
)

// Current145a8e2a0 reads count8 then35-byte basic equipment rows:
// slot8/template32/extensionLength32/flags8/weaponflags8*2/options10/appearance32*3/flag8.
// 145e50bb0 with mode0x32 always calls1471162d0 to read a length-prefixed
// extension. Ordinary stored equipment has no extension, so its length is0.
// This is separate from the212-byte inventory record used by NOTI14.
func BasicWithEquipment(b []byte, name string, items []characters.Item) ([]byte, error) {
	if IsEntry565ActorBasic(b) {
		return nil, fmt.Errorf("legacy 55.9 equipment patcher refused 56.5 actor_basic")
	}
	raw, e := characters.EncodeName(name)
	if e != nil {
		return nil, e
	}
	name = string(raw)
	offset := 180 + len(name)
	if len(b) != 442+len(name) || b[offset] != 0 {
		return nil, fmt.Errorf("unexpected basic actor envelope")
	}
	var rows []byte
	seen := map[uint16]bool{}
	for _, i := range items {
		if i.Space != 3 {
			continue
		}
		if i.Slot > 255 || i.Template == 0 || seen[i.Slot] {
			return nil, fmt.Errorf("invalid worn appearance record")
		}
		seen[i.Slot] = true
		row := make([]byte, 35)
		row[0] = byte(i.Slot)
		binary.LittleEndian.PutUint32(row[1:], i.Template)
		rows = append(rows, row...)
	}
	if len(seen) > 255 {
		return nil, fmt.Errorf("too many worn appearance records")
	}
	out := append([]byte(nil), b[:offset]...)
	out = append(out, byte(len(seen)))
	out = append(out, rows...)
	out = append(out, b[offset+1:]...)
	return out, nil
}
