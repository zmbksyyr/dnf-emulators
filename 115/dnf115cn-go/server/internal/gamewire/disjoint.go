package gamewire

import (
	"encoding/binary"
	"fmt"
)

type DisjointRequest struct {
	ToolSpace   byte
	ToolSlot    uint16
	Context     uint32
	SourceSlots []uint16
}

// DecodeDisjointRequest follows the current CN op26 writer captured from the
// Delilah machine: tool space, tool slot, context, source-count and u16 slots.
// The transport decryptor retains zero cipher padding to 16 bytes.
func DecodeDisjointRequest(b []byte) (DisjointRequest, error) {
	var out DisjointRequest
	if len(b) < 16 || len(b)%16 != 0 || b[7] == 0 || int(b[7]) > (len(b)-8)/2 {
		return out, fmt.Errorf("invalid disjoint request shape")
	}
	end := 8 + int(b[7])*2
	for _, v := range b[end:] {
		if v != 0 {
			return out, fmt.Errorf("nonzero disjoint transport tail")
		}
	}
	out = DisjointRequest{ToolSpace: b[0], ToolSlot: binary.LittleEndian.Uint16(b[1:]), Context: binary.LittleEndian.Uint32(b[3:])}
	seen := map[uint16]bool{}
	for offset := 8; offset < end; offset += 2 {
		slot := binary.LittleEndian.Uint16(b[offset:])
		if slot < 9 || slot > 64 || seen[slot] {
			return DisjointRequest{}, fmt.Errorf("unsupported disjoint source slot")
		}
		seen[slot] = true
		out.SourceSlots = append(out.SourceSlots, slot)
	}
	if out.ToolSpace != 0 {
		return DisjointRequest{}, fmt.Errorf("unsupported disjoint endpoint")
	}
	return out, nil
}

// DisjointSuccess follows current handler1456c2f60: success, consumed source
// slots, tool endpoint, then repeated reward slot/template/granted rows.
func DisjointSuccess(request DisjointRequest, rewardSlot uint16, rewardTemplate, granted uint32) []byte {
	b := []byte{1, byte(len(request.SourceSlots))}
	for _, slot := range request.SourceSlots {
		b = binary.LittleEndian.AppendUint16(b, slot)
	}
	b = append(b, request.ToolSpace)
	b = binary.LittleEndian.AppendUint16(b, request.ToolSlot)
	b = append(b, 1)
	b = binary.LittleEndian.AppendUint16(b, rewardSlot)
	b = binary.LittleEndian.AppendUint32(b, rewardTemplate)
	return binary.LittleEndian.AppendUint32(b, granted)
}
