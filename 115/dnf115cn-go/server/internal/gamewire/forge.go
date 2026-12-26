package gamewire

import (
	"encoding/binary"
	"fmt"
)

// ForgeFailureCode is the default 4-byte forging failure code
// (ForgingFailureCode in the CN115 blueprint).
const ForgeFailureCode uint16 = 1

// ForgeResultInput is the 16-byte forging receipt shared by success and normal
// forging failure ([8] distinguishes won=0 / failed=1).
type ForgeResultInput struct {
	MaterialSlot int16
	Remaining    uint32
	Before       byte
	After        byte
	Won          bool
	Space        byte
	Slot         int16
}

// EncodeForgeSuccess builds the fixed 16-byte ForgingCn115.Success layout:
//
//	[0]=1, [1:3]=MaterialSlot, [3:7]=remaining, [7]=before,
//	[8]=won?0:1, [9]=after, [10]=space, [11:13]=slot, [13:16]=0.
func EncodeForgeSuccess(in ForgeResultInput) ([]byte, error) {
	if in.Space != 0 && in.Space != 3 {
		return nil, fmt.Errorf("forge response: invalid target space %d", in.Space)
	}
	if in.MaterialSlot < 0 || in.Slot < 0 || in.MaterialSlot > 0x7fff || in.Slot > 0x7fff {
		return nil, fmt.Errorf("forge response: invalid slot target=%d material=%d", in.Slot, in.MaterialSlot)
	}
	if in.Before > 127 || in.After > 127 {
		return nil, fmt.Errorf("forge response: forging level out of range before=%d after=%d", in.Before, in.After)
	}
	out := make([]byte, 16)
	out[0] = 1
	binary.LittleEndian.PutUint16(out[1:3], uint16(in.MaterialSlot))
	binary.LittleEndian.PutUint32(out[3:7], in.Remaining)
	out[7] = in.Before
	if in.Won {
		out[8] = 0
	} else {
		out[8] = 1
	}
	out[9] = in.After
	out[10] = in.Space
	binary.LittleEndian.PutUint16(out[11:13], uint16(in.Slot))
	return out, nil
}

// EncodeForgeFailure builds the fixed 4-byte ForgingCn115.Failure layout:
// [0]=0, [1:3]=code, [3]=0.
func EncodeForgeFailure(code uint16) []byte {
	out := make([]byte, 4)
	binary.LittleEndian.PutUint16(out[1:3], code)
	return out
}
