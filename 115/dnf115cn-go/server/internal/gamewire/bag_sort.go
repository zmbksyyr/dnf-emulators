package gamewire

import (
	"encoding/binary"
	"fmt"
)

const (
	BagSortSlots      = 380
	BagSortPlainBytes = 768 // 384 u16: A, 380, 380-entry permutation, 0, 0
)

// BagSortRequest is CMD20 (ENUM_CMDPACKET_SORT_ITEM) plaintext.
//
// Wire layout (observed in request-49/request-124, 768 bytes):
//
//	u16[0]     A (observed 0x0200 and 0x0300; server does not depend on it)
//	u16[1]     380 (slot count)
//	u16[2..381] permutation p: old slot i -> new slot p[i]
//	u16[382]   0
//	u16[383]   0
type BagSortRequest struct {
	A           uint16
	Count       uint16
	Permutation [BagSortSlots]uint16
}

func ValidateBagSortPermutation(p []uint16) error {
	if len(p) != BagSortSlots {
		return fmt.Errorf("bag sort permutation has %d slots, want %d", len(p), BagSortSlots)
	}
	var seen [BagSortSlots]bool
	for old, next := range p {
		if int(next) >= BagSortSlots {
			return fmt.Errorf("bag sort target %d for old slot %d out of range", next, old)
		}
		if seen[next] {
			return fmt.Errorf("bag sort permutation duplicates target slot %d", next)
		}
		seen[next] = true
	}
	return nil
}

func DecodeBagSort(plain []byte) (BagSortRequest, error) {
	var out BagSortRequest
	if len(plain) != BagSortPlainBytes {
		return out, fmt.Errorf("unsupported bag sort envelope of %d bytes", len(plain))
	}
	words := make([]uint16, BagSortPlainBytes/2)
	for i := range words {
		words[i] = binary.LittleEndian.Uint16(plain[i*2:])
	}
	out.A = words[0]
	out.Count = words[1]
	if out.Count != BagSortSlots {
		return out, fmt.Errorf("bag sort slot count %d, want %d", out.Count, BagSortSlots)
	}
	copy(out.Permutation[:], words[2:2+BagSortSlots])
	if err := ValidateBagSortPermutation(out.Permutation[:]); err != nil {
		return out, err
	}
	if words[382] != 0 || words[383] != 0 {
		return out, fmt.Errorf("bag sort trailing alignment is not zero: %04x %04x", words[382], words[383])
	}
	return out, nil
}
