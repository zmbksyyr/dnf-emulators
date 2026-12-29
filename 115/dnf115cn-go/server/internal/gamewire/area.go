package gamewire

import "encoding/binary"

// CN NOTI23 145768530 and NOTI24 145752e00. Area placement binds the
// local actor before NOTI124 can evaluate the first-login tutorial route.
func UserArea(actor uint16, town, area uint32, x, y uint16) []byte {
	b := binary.LittleEndian.AppendUint16(nil, actor)
	b = binary.LittleEndian.AppendUint32(b, town)
	b = binary.LittleEndian.AppendUint32(b, area)
	b = binary.LittleEndian.AppendUint16(b, x)
	b = binary.LittleEndian.AppendUint16(b, y)
	return append(b, 0, 0)
}
func AreaUsers(actor uint16, town, area uint32, x, y uint16) []byte {
	b := binary.LittleEndian.AppendUint32(nil, town)
	b = binary.LittleEndian.AppendUint32(b, area)
	b = binary.LittleEndian.AppendUint16(b, 1)
	b = binary.LittleEndian.AppendUint16(b, actor)
	b = binary.LittleEndian.AppendUint16(b, x)
	b = binary.LittleEndian.AppendUint16(b, y)
	return append(b, 0, 0, 0)
}
