package gamewire

import (
	"encoding/binary"
	"fmt"
)

// Exact55 captured [add fatigue]490706432 request at13:37:35 carries0x3a.
// Earlier73 inference used the branch for the following parser tag.
// Generic sender146a2cb70 writes 63 bytes, padded to64: slot16,list8,
// instance32,action32,parameters32*3,opaque40. Only the no-parameter
// fatigue action is supported here, not the old reference's action54.
const FatigueAction55 uint32 = 58

func DecodeFatigueAction55(p []byte) (uint16, error) {
	if len(p) != 64 || binary.LittleEndian.Uint32(p[7:11]) != FatigueAction55 {
		return 0, fmt.Errorf("unsupported stackable action envelope")
	}
	slot := binary.LittleEndian.Uint16(p)
	if slot == 0 {
		return 0, fmt.Errorf("invalid fatigue potion slot")
	}
	for i, b := range p {
		if i < 2 || i >= 7 && i < 11 {
			continue
		}
		if b != 0 {
			return 0, fmt.Errorf("unsupported fatigue action parameter")
		}
	}
	return slot, nil
}
func FatiguePotionUsed55(slot uint16) []byte {
	p := binary.LittleEndian.AppendUint16([]byte{1}, slot)
	p = append(p, 0)
	return binary.LittleEndian.AppendUint32(p, FatigueAction55)
}
