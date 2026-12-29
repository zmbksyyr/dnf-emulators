package gamewire

import (
	"encoding/binary"
	"fmt"
)

const (
	SynopsisCommandOpcode      uint16 = 2079
	SynopsisNotificationOpcode uint16 = 2310
)

// ParseSynopsisReadID mirrors SynopsisCn115.ReadId: accepts decrypted body
// lengths 5 or 8 and reads int32 LE at [1:5].
func ParseSynopsisReadID(body []byte) (int32, error) {
	if len(body) != 5 && len(body) != 8 {
		return 0, fmt.Errorf("synopsis request body length = %d, want 5 or 8", len(body))
	}
	return int32(binary.LittleEndian.Uint32(body[1:5])), nil
}

// SynopsisSnapshot mirrors SynopsisCn115.Snapshot: [0]=0, [1:3]=int16 LE
// count, then count int32 LE ids, padded to an 8-byte boundary.
func SynopsisSnapshot(ids []int32) ([]byte, error) {
	if len(ids) > 32767 {
		return nil, fmt.Errorf("synopsis snapshot count = %d, want <= 32767", len(ids))
	}
	for _, id := range ids {
		if id < 0 {
			return nil, fmt.Errorf("synopsis id = %d, want >= 0", id)
		}
	}
	size := (3 + len(ids)*4 + 7) / 8 * 8
	body := make([]byte, size)
	binary.LittleEndian.PutUint16(body[1:3], uint16(len(ids)))
	for i, id := range ids {
		binary.LittleEndian.PutUint32(body[3+i*4:], uint32(id))
	}
	return body, nil
}
