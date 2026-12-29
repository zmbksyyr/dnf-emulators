package gamewire

import (
	"encoding/binary"
	"fmt"
)

type AreaChange struct {
	Town, Area   uint32
	X, Y         uint16
	Flag         byte
	PreviousTown uint32
	PreviousArea uint16
	Extra        uint32
	Tail         [2]byte
}

// CN sender 1470a31ed onward; both position fields are u16.
func DecodeAreaChange(p []byte) (AreaChange, error) {
	var r AreaChange
	if len(p) < 25 || len(p) > 32 {
		return r, fmt.Errorf("invalid area change length %d", len(p))
	}
	for _, v := range p[25:] {
		if v != 0 {
			return r, fmt.Errorf("unknown area change tail")
		}
	}
	r.Town = binary.LittleEndian.Uint32(p)
	r.Area = binary.LittleEndian.Uint32(p[4:])
	r.X = binary.LittleEndian.Uint16(p[8:])
	r.Y = binary.LittleEndian.Uint16(p[10:])
	r.Flag = p[12]
	r.PreviousTown = binary.LittleEndian.Uint32(p[13:])
	r.PreviousArea = binary.LittleEndian.Uint16(p[17:])
	r.Extra = binary.LittleEndian.Uint32(p[19:])
	copy(r.Tail[:], p[23:25])
	return r, nil
}

// IsTeleportSelection recognizes the exact current-client world-map transport
// shape captured from Seria room to West Coast. It only identifies protocol
// intent; the caller must still validate the destination against current PVF
// area existence, level/permission rules and walkable/entry bounds.
func (r AreaChange) IsTeleportSelection() bool {
	return r.Flag == 5 && r.PreviousTown != 0 && r.Extra == 0 && r.Tail == [2]byte{0, 5}
}

// IsCurrentAreaSentinel reports the 56.5.15.0 client shape captured in run33:
// destination town/area are both 0xFFFFFFFF while the source town/area and
// requested coordinates are present. Evidence:
// ffffffffffffffff2d02d2000526000000000000000000000000000000000000
// (town/area=-1, x=557, y=210, flag=5, previous=38/0, extra=0, tail=[0,0]).
// The sender-side business meaning still needs 565 client confirmation; callers
// must only use this to enter an explicitly guarded branch, never as a portal
// permission shortcut.
func (r AreaChange) IsCurrentAreaSentinel() bool {
	return r.Town == ^uint32(0) && r.Area == ^uint32(0) && r.Flag == 5 &&
		r.PreviousTown != 0 && r.Extra == 0 && r.Tail == [2]byte{0, 0}
}
func AreaFailure(code uint16, town, area uint32) []byte {
	return binary.LittleEndian.AppendUint32(binary.LittleEndian.AppendUint32(binary.LittleEndian.AppendUint16([]byte{0}, code), town), area)
}
