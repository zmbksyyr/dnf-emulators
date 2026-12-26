package gamewire

import (
	"encoding/binary"
	"fmt"
)

// Exact55 sender146404290: category u8, count u32, IDs u64.
func DecodeMailClaim(b []byte) (byte, []uint64, error) {
	c := mailCursor{b: b}
	v, e := c.take(1)
	if e != nil || v[0] != 0 {
		return 0, nil, fmt.Errorf("unsupported mail category")
	}
	n, e := c.u32()
	if e != nil || n == 0 || n > 255 {
		return 0, nil, fmt.Errorf("invalid mail claim count")
	}
	ids := make([]uint64, 0, n)
	seen := map[uint64]bool{}
	for j := uint32(0); j < n; j++ {
		raw, e := c.take(8)
		if e != nil {
			return 0, nil, e
		}
		id := binary.LittleEndian.Uint64(raw)
		if id == 0 || id > 1<<63-1 || seen[id] {
			return 0, nil, fmt.Errorf("invalid claim ID")
		}
		seen[id] = true
		ids = append(ids, id)
	}
	return v[0], ids, c.padding()
}

// 1456d1e82/u8, e8b/u32, ee6/u64, eef/u64, ef8/u32.
func MailClaimAck(category byte, ids []uint64) []byte {
	b := binary.LittleEndian.AppendUint32([]byte{1, category}, uint32(len(ids)))
	for _, id := range ids {
		b = binary.LittleEndian.AppendUint64(b, id)
		// 146404cf1 passes this second ID to1463f11b0's attachment-ID
		// vector lookup; it must match the summary claim ID, not zero.
		b = binary.LittleEndian.AppendUint64(b, id)
		b = binary.LittleEndian.AppendUint32(b, 0)
	}
	return b
}
