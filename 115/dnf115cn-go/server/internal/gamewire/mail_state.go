package gamewire

import (
	"encoding/binary"
	"fmt"
)

func DecodeMailRead(b []byte) ([]uint64, error) {
	ids, status, e := DecodeMailState(b)
	if e != nil {
		return nil, e
	}
	if status != 2 {
		return nil, fmt.Errorf("not a read request")
	}
	return ids, nil
}
func DecodeMailState(b []byte) ([]uint64, uint16, error) {
	c := mailCursor{b: b}
	count, e := c.u32()
	if e != nil || count == 0 || count > 255 {
		return nil, 0, fmt.Errorf("invalid mail state count")
	}
	ids := make([]uint64, 0, count)
	seen := map[uint64]bool{}
	for n := uint32(0); n < count; n++ {
		v, e := c.take(8)
		if e != nil {
			return nil, 0, e
		}
		id := binary.LittleEndian.Uint64(v)
		if id == 0 || id > uint64(^uint64(0)>>1) || seen[id] {
			return nil, 0, fmt.Errorf("invalid mail identity")
		}
		seen[id] = true
		ids = append(ids, id)
	}
	status, e := c.take(2)
	if e != nil || (binary.LittleEndian.Uint16(status) != 2 && binary.LittleEndian.Uint16(status) != 0) {
		return nil, 0, fmt.Errorf("mail state not yet supported")
	}
	return ids, binary.LittleEndian.Uint16(status), c.padding()
}
func MailReadAck(ids []uint64) []byte {
	return MailStateAck(ids, 2)
}
func MailStateAck(ids []uint64, status uint16) []byte {
	b := binary.LittleEndian.AppendUint32([]byte{1}, uint32(len(ids)))
	for _, id := range ids {
		b = binary.LittleEndian.AppendUint64(b, id)
		b = binary.LittleEndian.AppendUint16(b, status)
	}
	return b
}
