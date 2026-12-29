package gamewire

import (
	"encoding/binary"
	"testing"
)

func TestCurrentDisjointCaptureAndSuccessShape(t *testing.T) {
	captured := []byte{0, 255, 255, 61, 1, 0, 0, 1, 9, 0, 0, 0, 0, 0, 0, 0}
	r, e := DecodeDisjointRequest(captured)
	if e != nil || r.ToolSpace != 0 || r.ToolSlot != 65535 || r.Context != 317 || len(r.SourceSlots) != 1 || r.SourceSlots[0] != 9 {
		t.Fatalf("request=%+v err=%v", r, e)
	}
	b := DisjointSuccess(r, 65, 3037, 3)
	if len(b) != 18 || b[0] != 1 || b[1] != 1 || binary.LittleEndian.Uint16(b[2:]) != 9 || b[4] != 0 || binary.LittleEndian.Uint16(b[5:]) != 65535 || b[7] != 1 || binary.LittleEndian.Uint16(b[8:]) != 65 || binary.LittleEndian.Uint32(b[10:]) != 3037 || binary.LittleEndian.Uint32(b[14:]) != 3 {
		t.Fatalf("success=%x", b)
	}
}

func TestCurrentDisjointMultiSelectCapture(t *testing.T) {
	captured := []byte{0, 255, 255, 61, 1, 0, 0, 2, 10, 0, 11, 0, 0, 0, 0, 0}
	r, e := DecodeDisjointRequest(captured)
	if e != nil || len(r.SourceSlots) != 2 || r.SourceSlots[0] != 10 || r.SourceSlots[1] != 11 {
		t.Fatalf("request=%+v err=%v", r, e)
	}
	b := DisjointSuccess(r, 121, 3037, 6)
	if len(b) != 20 || b[1] != 2 || binary.LittleEndian.Uint16(b[2:]) != 10 || binary.LittleEndian.Uint16(b[4:]) != 11 || b[9] != 1 {
		t.Fatalf("multi success=%x", b)
	}
}
