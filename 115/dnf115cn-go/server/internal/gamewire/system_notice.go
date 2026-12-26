package gamewire

import "encoding/binary"

// Exact55 NOTI12 1457617d0: type8,actor16,flag8,GBK dstring256,
// sender dstring17,u32. Type3 reaches14642f400's system chat presentation.
// A failure ACK is still required separately to unlock the original action.
func SystemNotice(actor uint16, text string) ([]byte, error) {
	b := binary.LittleEndian.AppendUint16([]byte{3}, actor)
	b = append(b, 0)
	b, e := appendMailText(b, text, 256)
	if e != nil {
		return nil, e
	}
	b, e = appendMailText(b, "", 17)
	if e != nil {
		return nil, e
	}
	return binary.LittleEndian.AppendUint32(b, 0), nil
}
