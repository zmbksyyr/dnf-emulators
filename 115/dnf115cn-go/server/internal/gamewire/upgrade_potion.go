package gamewire

import "encoding/binary"

// UpgradePotionTimer is one NOTI257 entry: item id plus remaining whole seconds.
type UpgradePotionTimer struct {
	Item    uint32
	Seconds int32
}

// EncodeUpgradePotionTimers builds the op257 body from Cn110UpgradePotionTimers:
// [count byte] + count*(item u32 LE + seconds i32 LE), padded with zero bytes
// to an 8-byte boundary. An empty list returns nil (no packet is sent).
func EncodeUpgradePotionTimers(entries []UpgradePotionTimer) []byte {
	if len(entries) == 0 {
		return nil
	}
	n := 1 + len(entries)*8
	if rem := n % 8; rem != 0 {
		n += 8 - rem
	}
	out := make([]byte, n)
	out[0] = byte(len(entries))
	for i, e := range entries {
		off := 1 + i*8
		binary.LittleEndian.PutUint32(out[off:off+4], e.Item)
		binary.LittleEndian.PutUint32(out[off+4:off+8], uint32(e.Seconds))
	}
	return out
}
